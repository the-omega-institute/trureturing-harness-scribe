//! The command reports syntax failures before duplicate definitions. Use the
//! parser's recovery spans only to diagnose a rejected document. Never admit it.
use super::{invalid, ROOT};
use std::ops::Range;
use toml::de::{DeTable, DeValue, Error};

struct Document<'a> {
    path: &'a str,
    text: &'a str,
    lines: Vec<usize>,
}

impl Document<'_> {
    fn position(&self, offset: usize) -> String {
        let line = self.lines.partition_point(|&start| start <= offset);
        let column = self.text[self.lines[line - 1]..offset]
            .encode_utf16()
            .count()
            + 1;
        format!("({line},{column})")
    }

    fn at(&self, offset: usize, message: impl std::fmt::Display) -> String {
        format!(
            "{}{} : error : {message}\n",
            self.path,
            self.position(offset)
        )
    }

    fn duplicate(&self, table: &DeTable<'_>, span: Range<usize>) -> Option<String> {
        let raw = self.text.get(span.clone())?;
        let name = if raw.starts_with(['\'', '"']) {
            DeValue::parse(raw).ok()?.get_ref().as_str()?.to_owned()
        } else {
            raw.to_owned()
        };
        let prefix = self.text.get(..span.start)?;
        let line = prefix.rsplit('\n').next()?.trim_start();
        let (at, key, first) = if line == "[" {
            // A repeated header replaces its predecessor in the recovered table.
            let at = span.start - 1;
            let header = format!("[{raw}]");
            let start = self
                .lines
                .iter()
                .copied()
                .take_while(|i| *i < at)
                .find(|&i| {
                    self.text[i..]
                        .lines()
                        .next()
                        .is_some_and(|s| s.trim() == header)
                })?;
            let start = self.text.len() - self.text[start..].trim_start().len();
            let block = self.text.get(start..at)?.trim_end_matches('\n');
            let end = block.find("\n[").unwrap_or(block.len());
            (at, name, start..start + end)
        } else {
            let (key, first) = definition(table, &name, span.start, "", false, self.text)?;
            (span.start, key, first)
        };
        let pos = self.position(first.start);
        let original = self
            .text
            .get(first)?
            .replace('\n', "␤")
            .replace('\t', "\\t");
        Some(self.at(at, format!("The key `{key}` is already defined at {pos} with `{original}` and cannot be redefined")))
    }

    fn array_separator(&self, at: usize) -> String {
        self.at(
            at,
            "Missing a `,` (token: comma) to separate items in an array",
        )
    }

    fn inline_separator(&self, at: usize, in_array: bool) -> Option<(usize, String)> {
        let tail = self.text.get(at..)?;
        let (key, _) = tail.split_once('=')?;
        let equals = at + key.len();
        let key = key.trim_end();
        let close = at + tail.find('}')?;
        let mut report = self.at(at, format!("Unexpected token `Invalid` while parsing inline table. Expecting a bare key or string instead of `{key}`"));
        if in_array {
            report += &self.at(at, format!("Unexpected token `{key}` (token: `Invalid`). Expecting a closing `]` for an array"));
        }
        report += &self.at(
            at,
            format!("Unexpected token found `{key}` while expecting token `newline`"),
        );
        report += &self.at(equals, "Unexpected token [=] found");
        report += &self.at(close, "Expecting `=` after a key instead of }");
        Some((close, report))
    }

    // A numeric value and an unquoted next key may be recovered as a single
    // scalar followed by an extra '='. Report the missing separator only once.
    fn inline_recovery(&self, table: &DeTable<'_>, error: &Error) -> Option<(usize, String)> {
        let span = error.span()?;
        let at = if error
            .message()
            .starts_with("missing comma between key-value pairs")
        {
            span.start
        } else if error.message().starts_with("string values must be quoted")
            && self.text.get(span.end..)?.trim_start().starts_with('=')
        {
            let token = self.text.get(span.clone())?;
            let (value, key) = token.split_once(char::is_whitespace)?;
            DeValue::parse(value).ok()?;
            span.end - key.trim_start().len()
        } else {
            return None;
        };
        self.inline_separator(at, in_array(table, at))
    }

    fn leading_zero(&self, at: usize) -> Option<String> {
        let start = if self.text.get(..at)?.ends_with(['+', '-']) {
            at - 1
        } else {
            at
        };
        let number = self
            .text
            .get(start..)?
            .split(|c: char| !c.is_ascii_digit() && !matches!(c, '_' | '+' | '-' | '.' | 'e' | 'E'))
            .next()?
            .replace('_', "");
        let unsigned = number.trim_start_matches(['+', '-']);
        let mut detail = String::new();
        if unsigned.starts_with("00") {
            detail += &self.at(at + 1, "Multiple leading 0 are not allowed");
        }
        if unsigned.chars().any(|c| c != '0') {
            let kind = if number.contains(['.', 'e', 'E']) {
                "float"
            } else {
                "integer"
            };
            detail += &self.at(
                at,
                format!("Unexpected leading zero (`0`) for {kind} `{number}`"),
            );
        }
        (!detail.is_empty()).then_some(detail)
    }

    // Unquoted adjacent values can be lexed as a single candidate date/time.
    // Only split a rejected scalar inside an array.
    fn adjacent_items(&self, token: &str, end: usize) -> Option<String> {
        let first = token.split_whitespace().next()?;
        DeValue::parse(first).ok()?;
        let mut result = String::new();
        let mut tail = token.strip_prefix(first)?.trim_start();
        while let Some(item) = tail.split_whitespace().next() {
            result += &self.array_separator(end - tail.len());
            tail = tail.strip_prefix(item)?.trim_start();
        }
        (!result.is_empty()).then_some(result)
    }

    fn diagnostic(&self, table: &DeTable<'_>, error: &Error) -> Option<String> {
        let span = error.span()?;
        let at = span.start;
        let before = self.text.get(..at)?;
        let rest = self.text.get(at..)?;
        let token = self.text.get(span.clone())?;
        let word = rest
            .split(|c: char| !c.is_ascii_alphanumeric() && c != '-' && c != '_')
            .next()?;
        let reason = error.message().split(", expected").next()?;
        let message = match reason {
            "duplicate key" => return self.duplicate(table, span),
            "key with no value" => {
                let key = if word.is_empty() {
                    rest.chars().next()?.to_string().replace('\n', "␤")
                } else { word.to_owned() };
                format!("Expecting `=` after a key instead of {key}")
            }
            "unclosed table" if rest.starts_with('\n') =>
                "Unexpected token found `␤` (token: `newline`) while expecting `]` (token: `closebracket`)".into(),
            "missing comma between array elements" => return Some(self.array_separator(at)),
            "extra comma in array" => {
                let mut report = self.at(at, "Unexpected token `,` for a value");
                let next = rest.strip_prefix(',')?.trim_start();
                if !next.is_empty() && !next.starts_with(']') {
                    report += &self.array_separator(self.text.len() - next.len());
                }
                return Some(report);
            }
            "string values must be quoted" | "invalid float" | "invalid boolean" => {
                if rest.starts_with('\n') {
                    "Unexpected token end-of-line found while expecting a value".into()
                } else if !word.is_empty() {
                    if token.contains(char::is_whitespace) && in_array(table, at) {
                        if let Some(report) = self.adjacent_items(token, span.end) {
                            return Some(report);
                        }
                    }
                    if let Some(tail) = word.strip_prefix("false").or_else(|| word.strip_prefix("true")) {
                        if !tail.is_empty() && tail.bytes().all(|b| b.is_ascii_digit()) {
                            return Some(self.at(at + word.len() - tail.len(), format!("Unexpected token found `{tail}` (token: `integer`) while expecting token `newline`")));
                        }
                    }
                    format!("Unexpected token `{word}` for a value")
                } else { return None; }
            }
            "unexpected leading zero" => return self.leading_zero(at),
            "invalid basic string" if rest.starts_with('\n') => {
                return Some(self.at(at, "Invalid newline in a string") +
                    &self.at(at, "Invalid End-Of-File found on string literal"));
            }
            "invalid basic string" if rest.starts_with(char::is_control) =>
                return Some(self.at(before.rfind('"')?, "Invalid control character found ")),
            "invalid comment character" =>
                format!("Invalid control character U+{:04X} in comment", rest.chars().next()? as u32),
            "missing escaped value" => format!(r#"Unexpected escape character [{}] in string. Only b t n f r e \ " xHH u0000-uFFFF U00000000-UFFFFFFFF are allowed"#, rest.chars().next()?),
            "invalid value" if before.ends_with("\\u") || before.ends_with("\\U") => {
                let raw = rest.get(..if before.ends_with("\\u") { 4 } else { 8 })?;
                return Some(self.at(at - 1, format!("Invalid Unicode scalar value [{raw}]")));
            }
            "unclosed array" => {
                let closing = "Unexpected token `<eof>` (token: `Eof`). Expecting a closing `]` for an array";
                return Some(if self.text.trim_end().ends_with(['[', ',']) {
                    self.at(self.text.len(), "Unexpected token `<eof>` for a value") + &self.at(0, closing)
                } else {
                    self.at(self.text.len(), closing)
                });
            }
            _ => return None,
        };
        Some(self.at(at, message))
    }

    // A syntactically valid unsigned integer can exceed toml::Value's i64.
    // Both registry integer fields reject the entire upper half of u64.
    fn integer_error(&self, table: &DeTable<'_>, error: &Error) -> Option<String> {
        let span = error.span()?;
        let token = self.text.get(span.clone())?;
        let parsed = DeValue::parse(token).ok()?;
        let num = parsed.get_ref().as_integer()?;
        let (kind, max) = match num.radix() {
            16 => ("hexadecimal", 16),
            8 => ("octal", 21),
            2 => ("binary", 64),
            _ => ("decimal", usize::MAX),
        };
        let message = if num.as_str().len() > max {
            format!(
                "Invalid size of {kind} integer. Expecting less than or equal {max} {kind} digits"
            )
        } else if u64::from_str_radix(num.as_str(), num.radix()).is_err() {
            format!("Unable to parse integer `{token}`")
        } else if self.path == ROOT
            && table
                .get("schema_version")
                .is_some_and(|v| v.span() == span)
        {
            return Some(invalid(ROOT, "root schema_version must be 2, 3, 4, 5 or 6"));
        } else if self.path == ROOT
            && table
                .get("residence_policy")?
                .get_ref()
                .get("known_violation_count")?
                .span()
                == span
        {
            return Some(invalid(
                &format!("{ROOT}:residence_policy"),
                "known_violation_count must be a non-negative 32-bit integer",
            ));
        } else {
            return None;
        };
        Some(invalid(
            self.path,
            format!("invalid TOML: {}", self.at(span.start, message)),
        ))
    }
}

// Resolve a diagnostic to its original declaration, including inline tables and
// the array index in the qualified name. Spans come from the decoded keys.
fn definition(
    table: &DeTable<'_>,
    name: &str,
    at: usize,
    prefix: &str,
    inline: bool,
    text: &str,
) -> Option<(String, Range<usize>)> {
    let mut found = None;
    for (key, value) in table.iter().filter(|(k, _)| k.span().start < at) {
        let start = key.span().start;
        let path = format!("{prefix}{}", key.get_ref());
        let span = value.span();
        if key.get_ref() == name {
            let end = if inline {
                span.end
            } else {
                span.end + text.get(span.end..)?.find('\n').unwrap_or(0)
            };
            found = Some((path.clone(), start..end));
        }
        if let Some(nested) = value.get_ref().as_table() {
            let is_inline = text.get(span.clone())?.starts_with('{');
            if !is_inline || span.contains(&at) {
                if let Some(hit) =
                    definition(nested, name, at, &format!("{path}."), is_inline, text)
                {
                    found = Some(hit);
                }
            }
        } else if let Some(items) = value.get_ref().as_array() {
            for (i, item) in items
                .iter()
                .enumerate()
                .filter(|(_, item)| item.span().contains(&at))
            {
                if let Some(nested) = item.get_ref().as_table() {
                    let child = format!("{path}.[{i}].");
                    if let Some(hit) = definition(nested, name, at, &child, true, text) {
                        found = Some(hit);
                    }
                }
            }
        }
    }
    found
}

fn in_array(table: &DeTable<'_>, at: usize) -> bool {
    table.values().any(|v| {
        (v.span().contains(&at) && v.get_ref().is_array())
            || v.get_ref()
                .as_table()
                .is_some_and(|nested| in_array(nested, at))
    })
}

pub(super) fn syntax(path: &str, text: &str, error: Error) -> String {
    let (table, mut errors) = DeTable::parse_recoverable(text);
    let mut lines = vec![0];
    lines.extend(text.match_indices('\n').map(|(i, _)| i + 1));
    let doc = Document { path, text, lines };
    let table = table.get_ref();
    if errors.is_empty() {
        if let Some(diagnostic) = doc.integer_error(table, &error) {
            return diagnostic;
        }
        errors.push(error);
    }
    errors.sort_by_key(|e| e.span().map(|s| s.start));
    let duplicates: Vec<_> = errors
        .iter()
        .map(|e| e.message() == "duplicate key")
        .collect();
    let validation = crate::policy::validation_only(&duplicates);
    let mut detail = String::new();
    let mut consumed = 0;
    for (error, duplicate) in errors.iter().zip(duplicates) {
        if duplicate != validation || error.span().is_some_and(|span| span.start < consumed) {
            continue;
        }
        if let Some((close, report)) = doc.inline_recovery(table, error) {
            consumed = close + 1;
            detail += &report;
            continue;
        }
        detail += &doc
            .diagnostic(table, error)
            .unwrap_or_else(|| error.to_string());
    }
    invalid(path, format!("invalid TOML: {detail}"))
}
