use super::{invalid, source::fragment, Result, Table, Value, ROOT};
use regex::Regex;

pub(crate) struct Link {
    pub kind: String,
    pub target: String,
}

fn literal(s: &str) -> bool {
    s.split('/').all(|part| !matches!(part, "" | "." | ".."))
        && !s.chars().any(|c| {
            c.is_control() || c.is_whitespace() || matches!(c, '\\' | '*' | '?' | '[' | ']' | ':')
        })
}

fn protected(s: &str) -> bool {
    s.split('/')
        .any(|part| part.eq_ignore_ascii_case(".git") || part.eq_ignore_ascii_case(".lake"))
        || s == ROOT
        || s.strip_prefix("Meta/").is_some_and(fragment)
}

pub(super) fn parse(t: &Table, at: &str) -> Result<Option<Link>> {
    let Some(raw) = t.get("symlink") else {
        return Ok(None);
    };
    let malformed = || {
        invalid(at,"symlink requires a literal committed-source path and exactly target and kind (file or directory)")
    };
    let link = raw
        .as_table()
        .filter(|l| l.len() == 2)
        .ok_or_else(malformed)?;
    let target = link
        .get("target")
        .and_then(Value::as_str)
        .ok_or_else(malformed)?;
    let kind = link
        .get("kind")
        .and_then(Value::as_str)
        .filter(|s| matches!(*s, "file" | "directory"))
        .ok_or_else(malformed)?;
    let path = t
        .get("pattern")
        .and_then(Value::as_str)
        .filter(|s| literal(s))
        .ok_or_else(malformed)?;
    if t["runtime_disposition"].as_str() != Some("committed-source") {
        return Err(malformed());
    }
    let mut parts: Vec<_> = path.split('/').collect();
    parts.pop();
    let mut descending = false;
    for part in target.split('/') {
        if part == ".." && !descending && !parts.is_empty() {
            parts.pop();
        } else if literal(part) {
            parts.push(part);
            descending = true;
        } else {
            return Err(invalid(
                at,
                "symlink target must be a canonical relative path within the repository",
            ));
        }
    }
    if parts.is_empty() {
        return Err(invalid(at, "symlink cannot target the repository root"));
    }
    let resolved = parts.join("/");
    if protected(path)
        || protected(&resolved)
        || ROOT.starts_with(&format!("{path}/"))
        || resolved == path
        || resolved.starts_with(&format!("{path}/"))
        || kind == "directory" && path.starts_with(&format!("{resolved}/"))
    {
        return Err(invalid(
            at,
            "symlink cannot alias Git/cache state, FILEMAP, itself or an ancestor directory",
        ));
    }
    Ok(Some(Link {
        kind: kind.into(),
        target: target.into(),
    }))
}

pub(crate) struct Pattern {
    pub text: String,
    wildcard: Option<Regex>,
}

impl Pattern {
    pub(super) fn new(text: &str) -> Result<Self> {
        if text.trim() != text
            || !text.bytes().all(|b| (32..=126).contains(&b))
            || text.contains(['\\', '?'])
            || text.split('/').any(|s| matches!(s, "" | "." | ".."))
        {
            return Err(format!("unsafe FILEMAP pattern: {text}"));
        }
        let wildcard = if text.contains('*') {
            let mut expr = String::from(r"\A");
            let mut tail = text;
            while let Some((prefix, suffix)) = tail.split_once('*') {
                expr.push_str(&regex::escape(prefix));
                if let Some(next) = suffix.strip_prefix("*/") {
                    expr.push_str("(?:.*/)?");
                    tail = next;
                } else if let Some(next) = suffix.strip_prefix('*') {
                    expr.push_str(".*");
                    tail = next;
                } else {
                    expr.push_str("[^/]*");
                    tail = suffix;
                }
            }
            expr.push_str(&regex::escape(tail));
            expr.push_str(r"\z");
            Some(Regex::new(&expr).map_err(|e| e.to_string())?)
        } else {
            None
        };
        Ok(Self {
            text: text.into(),
            wildcard,
        })
    }

    pub(super) fn matches(&self, path: &str) -> bool {
        self.wildcard
            .as_ref()
            .map_or_else(|| self.text == path, |r| r.is_match(path))
    }
}

pub(super) fn exclusions(t: &Table, at: &str) -> Result<Vec<Pattern>> {
    let Some(raw) = t.get("exclude") else {
        return Ok(Vec::new());
    };
    let bad = || invalid(at, "exclude must be a non-empty string array");
    let values = raw
        .as_array()
        .filter(|a| !a.is_empty())
        .ok_or_else(bad)?
        .iter()
        .map(|v| v.as_str().ok_or_else(bad))
        .collect::<Result<Vec<_>>>()?;
    if values
        .windows(2)
        .any(|p| p[0].encode_utf16().cmp(p[1].encode_utf16()).is_ge())
    {
        return Err(invalid(at, "exclude must be unique and ordinally sorted"));
    }
    values.into_iter().map(Pattern::new).collect()
}
