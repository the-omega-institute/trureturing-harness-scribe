//! FILEMAP v6. Read exactly the named siblings and keep source order until
//! every document has passed its local ordering and shape checks.
use crate::policy;
use std::{collections::HashSet, path::Path};
use value::{Table, Value};

mod links;
mod source;
mod syntax;
mod value;
use links::{Link, Pattern};

const ROOT: &str = "Meta/FILEMAP.toml";
type Result<T> = std::result::Result<T, String>;

pub(super) struct Manifest {
    pub desired: String,
    pub count: i64,
    pub status: String,
    pub case_id: String,
    pub entries: Vec<Entry>,
}

pub(super) struct Entry {
    pub pattern: Pattern,
    pub exclusions: Vec<Pattern>,
    pub kind: String,
    pub violation: bool,
    pub link: Option<Link>,
    pub producer: String,
    pub consumers: Vec<String>,
    pub verifiers: Vec<String>,
    artifact: String,
}

fn invalid(at: &str, message: impl std::fmt::Display) -> String {
    format!("Invalid FILEMAP at {at}: {message}.")
}

fn exact(table: &Table, at: &str, expected: &[&str]) -> Result<()> {
    let mut extra: Vec<_> = table
        .keys()
        .map(String::as_str)
        .filter(|k| !expected.contains(k))
        .collect();
    let mut missing: Vec<_> = expected
        .iter()
        .copied()
        .filter(|k| !table.contains_key(*k))
        .collect();
    if extra.is_empty() && missing.is_empty() {
        return Ok(());
    }
    extra.sort_by(|a, b| a.encode_utf16().cmp(b.encode_utf16()));
    missing.sort_unstable();
    Err(invalid(
        at,
        format!(
            "unknown keys [{}] or missing keys [{}]",
            extra.join(", "),
            missing.join(", ")
        ),
    ))
}

fn string<'a>(table: &'a Table, key: &str, at: &str) -> Result<&'a str> {
    table
        .get(key)
        .and_then(Value::as_str)
        .filter(|s| !s.is_empty() && s.trim() == *s)
        .ok_or_else(|| invalid(at, format!("{key} must be a non-empty canonical string")))
}

fn name(value: &str, at: &str) -> Result<String> {
    if !policy::name(value.as_bytes()) {
        return Err(invalid(at, "value is not a canonical program/check name"));
    }
    Ok(value.into())
}

fn required_name(table: &Table, key: &str, at: &str) -> Result<String> {
    name(string(table, key, at)?, &format!("{at}:{key}"))
}

fn names(table: &Table, key: &str, at: &str) -> Result<Vec<String>> {
    let items = table[key]
        .as_array()
        .filter(|a| !a.is_empty())
        .ok_or_else(|| invalid(at, format!("{key} must be a non-empty string array")))?;
    let mut values = Vec::new();
    for (index, value) in items.iter().enumerate() {
        let s = value
            .as_str()
            .ok_or_else(|| invalid(at, format!("{key} must contain only strings")))?;
        values.push(name(s, &format!("{at}:{key}[{index}]"))?);
    }
    let mut seen = HashSet::new();
    if !values.is_sorted() || !values.iter().all(|n| seen.insert(n.to_ascii_lowercase())) {
        return Err(invalid(
            at,
            format!("{key} must be unique (without case collisions) and ordinally sorted"),
        ));
    }
    Ok(values)
}

fn flag(table: &Table, key: &str, at: &str) -> Result<bool> {
    match table.get(key) {
        None => Ok(false),
        Some(Value::Boolean(true)) => Ok(true),
        _ => Err(invalid(
            at,
            format!("{key} must be the canonical boolean true"),
        )),
    }
}

fn entry(table: &Table, at: &str) -> Result<Entry> {
    if !table.contains_key("admission_plane") {
        return Err(invalid(
            at,
            "FILEMAP-ADMISSION-PLANE-MISSING: admission_plane is required",
        ));
    }
    let raw = |key: &str| table.get(key).and_then(Value::as_str);
    let local = raw("runtime_disposition") == Some("run-local");
    let generated = raw("kind") == Some("generated");
    let artifact = raw("artifact_id");
    let projected = policy::projection_fields(
        local,
        raw("runtime_disposition") == Some("committed-source"),
        generated,
        artifact == Some("none"),
        artifact.is_some_and(|s| s != "none"),
        raw("pattern").is_some_and(|s| s.contains('*')),
    );
    let mut keys = vec![
        "admission_plane",
        "artifact_id",
        "consumed_by",
        "kind",
        "pattern",
        "produced_by",
        "runtime_disposition",
        "verified_by",
    ];
    if projected {
        keys.extend(["history_requirement", "mode"]);
    } else if !local && table.contains_key("residence_violation") {
        keys.push("residence_violation");
    }
    keys.extend(
        ["symlink", "digestion_source", "exclude"]
            .into_iter()
            .filter(|k| table.contains_key(*k)),
    );
    exact(table, at, &keys)?;
    flag(table, "digestion_source", at)?;
    let link = links::parse(table, at)?;
    let pattern = Pattern::new(string(table, "pattern", at)?)?;
    let kind = string(table, "kind", at)?;
    if !matches!(kind, "truth" | "program" | "data" | "generated" | "ledger") {
        return Err(invalid(
            at,
            "kind must be truth, program, data, generated, or ledger",
        ));
    }
    if !matches!(raw("admission_plane"), Some("judge" | "content")) {
        return Err(invalid(
            at,
            "FILEMAP-ADMISSION-PLANE-INVALID: admission_plane must be judge or content",
        ));
    }
    let producer = required_name(table, "produced_by", at)?;
    let consumers = names(table, "consumed_by", at)?;
    let verifiers = names(table, "verified_by", at)?;
    let violation = flag(table, "residence_violation", at)?;
    if violation && kind != "data" {
        return Err(invalid(
            at,
            "residence_violation is valid only for data entries",
        ));
    }
    if generated {
        if producer == "none" {
            return Err(invalid(at, "generated produced_by must name a producer"));
        }
        if !verifiers.contains(&producer) {
            return Err(invalid(
                at,
                "generated verified_by must include its producer",
            ));
        }
    }
    let artifact = required_name(table, "artifact_id", at)?;
    let disposition = string(table, "runtime_disposition", at)?;
    if !matches!(
        disposition,
        "committed-source" | "committed-ledger" | "run-local"
    ) {
        return Err(invalid(
            at,
            "runtime_disposition must be committed-source, committed-ledger, or run-local",
        ));
    }
    if projected {
        let mode = string(table, "mode", at)?;
        let history = string(table, "history_requirement", at)?;
        if !policy::artifact(
            generated,
            artifact != "none",
            history == "not-required",
            mode.as_bytes(),
        ) {
            return Err(invalid(
                at,
                "generated artifact projection fields are invalid",
            ));
        }
    }
    if disposition == "committed-ledger" && kind != "ledger" {
        return Err(invalid(
            at,
            "committed-ledger disposition requires ledger kind",
        ));
    }
    if kind == "ledger" && disposition != "committed-ledger" {
        return Err(invalid(
            at,
            "ledger kind requires committed-ledger disposition",
        ));
    }
    Ok(Entry {
        pattern,
        exclusions: links::exclusions(table, at)?,
        kind: kind.into(),
        violation,
        link,
        producer,
        consumers,
        verifiers,
        artifact,
    })
}

// The original diagnostic interpolates the decoded object, not TOML source.
fn selector_display(value: &Value) -> String {
    match value {
        Value::String(s) => s.clone(),
        Value::Boolean(true) => "True".into(),
        Value::Boolean(false) => "False".into(),
        Value::Array(_) => "Tomlyn.Model.TomlArray".into(),
        Value::Table(_) => "Tomlyn.Model.TomlTable".into(),
        Value::Float(v) if v.is_infinite() => if v.is_sign_negative() {
            "-Infinity"
        } else {
            "Infinity"
        }
        .into(),
        Value::Float(v) => {
            // General double format uses a signed exponent with at least two digits.
            if v.is_finite() && *v != 0.0 && !(1e-4..1e17).contains(&v.abs()) {
                let scientific = format!("{v:E}");
                if let Some((mantissa, exponent)) = scientific.split_once('E') {
                    if let Ok(exponent) = exponent.parse::<i32>() {
                        return format!("{mantissa}E{exponent:+03}");
                    }
                }
            }
            v.to_string()
        }
        Value::Integer(v) => v.to_string(),
        Value::Datetime(v) => v.to_string(),
    }
}

fn selectors(table: &Table, key: &str, valid: impl Fn(&str) -> bool) -> Result<()> {
    let values = table[key]
        .as_array()
        .filter(|a| !a.is_empty())
        .ok_or_else(|| invalid(ROOT, format!("{key} must be a non-empty array")))?;
    let mut seen = HashSet::new();
    for value in values {
        if !value
            .as_str()
            .is_some_and(|s| valid(s) && seen.insert(s.to_ascii_lowercase()))
        {
            let text = selector_display(value);
            return Err(invalid(
                ROOT,
                format!("invalid, duplicate, or case-colliding {key} value: {text}"),
            ));
        }
    }
    Ok(())
}

fn evidence(root: &Table) -> Result<()> {
    let t = root["evidence"]
        .as_table()
        .ok_or_else(|| invalid(ROOT, "evidence must be a table"))?;
    exact(t, &format!("{ROOT}:evidence"), &["artifact_kinds"])?;
    let kinds = t["artifact_kinds"]
        .as_table()
        .filter(|t| !t.is_empty())
        .ok_or_else(|| invalid(ROOT, "evidence.artifact_kinds must be a non-empty table"))?;
    for (key, value) in kinds {
        // The original .NET '$' anchor also accepts one final LF.
        let id = key.strip_suffix('\n').unwrap_or(key);
        if !id.as_bytes().first().is_some_and(u8::is_ascii_lowercase)
            || !id
                .bytes()
                .all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || c == b'-')
        {
            return Err(invalid(
                ROOT,
                format!("invalid, duplicate, or case-colliding artifact kind: {key}"),
            ));
        }
        let t = value
            .as_table()
            .ok_or_else(|| invalid(ROOT, format!("artifact kind {key} must be a table")))?;
        exact(
            t,
            &format!("{ROOT}:{key}"),
            &["profile", "selectors", "path_selectors"],
        )?;
        if !matches!(
            string(t, "profile", ROOT)?,
            "structured-json" | "structured-yaml" | "opaque-text"
        ) {
            return Err(invalid(ROOT, format!("unknown Evidence profile for {key}")));
        }
        selectors(t, "selectors", |s| {
            let text = s.strip_suffix('\n').unwrap_or(s);
            !text.is_empty()
                && !matches!(s, "." | "..")
                && text
                    .bytes()
                    .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'_' | b'.' | b'-'))
        })?;
        selectors(t, "path_selectors", |s| {
            matches!(
                s,
                "experiments" | "formal" | "kernels" | "special" | "values"
            )
        })?;
    }
    Ok(())
}

pub(super) fn load(root: &Path) -> Result<Manifest> {
    let documents = source::read(root)?;
    let table = &documents[0].1;
    let mut keys = vec!["evidence", "residence_policy", "schema_version"];
    keys.extend(
        ["include", "files"]
            .into_iter()
            .filter(|k| table.contains_key(*k)),
    );
    if keys.len() == 3 {
        return Err(invalid(ROOT, "files or include must be present"));
    }
    exact(table, ROOT, &keys)?;
    if table["schema_version"].as_integer() != Some(6) {
        return Err(invalid(ROOT, "schema_version must be 6"));
    }
    let policy = table["residence_policy"]
        .as_table()
        .ok_or_else(|| invalid(ROOT, "residence_policy must be a table"))?;
    let at = &format!("{ROOT}:residence_policy");
    exact(
        policy,
        at,
        &["case_id", "desired", "known_violation_count", "status"],
    )?;
    let count = policy["known_violation_count"]
        .as_integer()
        .filter(|v| (0..=i32::MAX as i64).contains(v))
        .ok_or_else(|| {
            invalid(
                at,
                "known_violation_count must be a non-negative 32-bit integer",
            )
        })?;
    let mut manifest = Manifest {
        count,
        case_id: required_name(policy, "case_id", at)?,
        desired: string(policy, "desired", at)?.into(),
        status: string(policy, "status", at)?.into(),
        entries: Vec::new(),
    };
    let entries = &mut manifest.entries;
    for (path, document) in &documents {
        if let Some(files) = document.get("files") {
            let start = entries.len();
            for (i, table) in source::files(files, path)?.into_iter().enumerate() {
                entries.push(entry(table, &format!("{path}:files[{i}]"))?);
            }
            if !entries[start..].is_sorted_by_key(|e| &e.pattern.text) {
                return Err(invalid(
                    path,
                    "file patterns must be unique and ordinally sorted",
                ));
            }
        }
    }
    entries.sort_by(|a, b| a.pattern.text.cmp(&b.pattern.text));
    if entries
        .windows(2)
        .any(|p| p[0].pattern.text == p[1].pattern.text)
    {
        return Err(invalid(
            ROOT,
            "file patterns must be unique and ordinally sorted across all included files",
        ));
    }
    let mut artifacts = HashSet::new();
    if entries
        .iter()
        .any(|e| e.artifact != "none" && !artifacts.insert(e.artifact.to_ascii_lowercase()))
    {
        return Err(invalid(
            ROOT,
            "artifact_id values other than none must be unique",
        ));
    }
    for e in entries.iter().filter(|e| e.link.is_some()) {
        let path = &e.pattern.text;
        if entries
            .iter()
            .filter(|e| e.pattern.matches(path) && !e.exclusions.iter().any(|x| x.matches(path)))
            .count()
            != 1
        {
            return Err(invalid(
                ROOT,
                format!("symlink path {path} must match exactly one FILEMAP entry"),
            ));
        }
    }
    evidence(table)?;
    Ok(manifest)
}
