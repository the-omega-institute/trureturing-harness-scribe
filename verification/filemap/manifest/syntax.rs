//! The command reports syntax failures before duplicate definitions. Use the
//! parser's recovery spans only to diagnose a rejected document. Never admit it.
use super::{invalid, Result, Table};
use std::ops::Range;
use toml::de::{DeTable, DeValue, Error};
use toml_parser::{
    parser::{parse_document, Event, EventKind, RecursionGuard},
    Source,
};

mod declarations;
mod scalar;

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

    fn duplicate(
        &self,
        table: &DeTable<'_>,
        list: &[declarations::Declaration],
        span: Range<usize>,
    ) -> Option<String> {
        let (at, key, first) = if let Some(hit) = declarations::original(list, span.start) {
            hit
        } else {
            let raw = self.text.get(span.clone())?;
            let name = if raw.starts_with(['\'', '"']) {
                DeValue::parse(raw).ok()?.get_ref().as_str()?.to_owned()
            } else {
                raw.to_owned()
            };
            let (key, first) = definition(table, &name, span.start, "", false, self.text)?;
            (span.start, key, first)
        };
        let pos = self.position(first.start);
        let original = self
            .text
            .get(first)?
            .trim_end_matches('\n')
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

    // A failed assignment can consume its next key as a value. Locate the
    // following token so the secondary diagnostic points to the actual boundary.
    fn assignment_tail(&self, equals: usize) -> Option<String> {
        let value = self.text.get(equals + 1..)?.trim_start_matches([' ', '\t']);
        let first = Source::new(value).lex().next()?;
        let rest = value
            .get(first.span().end()..)?
            .trim_start_matches([' ', '\t']);
        let at = self.text.len() - rest.len();
        let next = rest.chars().next()?.to_string().replace('\n', "␤");
        Some(
            self.at(equals, "Unexpected token [=] found")
                + &self.at(at, format!("Expecting `=` after a key instead of {next}")),
        )
    }

    fn inline_separator(&self, at: usize, in_array: bool) -> Option<(usize, String)> {
        let tail = self.text.get(at..)?;
        let (key, _) = tail.split_once('=')?;
        let equals = at + key.len();
        let key = key.trim_end();
        let close = at + tail.find('}')?;
        let (kind, suffix) = if key.starts_with(['"', '\'']) {
            ("String", " (token: `string`)")
        } else {
            ("Invalid", "")
        };
        let mut report = self.at(at, format!("Unexpected token `{kind}` while parsing inline table. Expecting a bare key or string instead of `{key}`"));
        if in_array {
            report += &self.at(at, format!("Unexpected token `{key}` (token: `{kind}`). Expecting a closing `]` for an array"));
        }
        report += &self.at(
            at,
            format!("Unexpected token found `{key}`{suffix} while expecting token `newline`"),
        );
        report += &self.assignment_tail(equals)?;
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
        let mut result = String::new();
        if DeValue::parse(first).is_err() {
            result += &self.at(
                end - token.len(),
                format!("Unexpected token `{first}` for a value"),
            );
        }
        let mut tail = token.strip_prefix(first)?.trim_start();
        while let Some(item) = tail.split_whitespace().next() {
            let at = end - tail.len();
            if DeValue::parse(item).is_err() {
                result += &self.at(at, format!("Unexpected token `{item}` (token: `Invalid`). Expecting a closing `]` for an array"));
                result += &self.at(
                    at,
                    format!("Unexpected token found `{item}` while expecting token `newline`"),
                );
                if self.text.get(end..)?.starts_with(']') {
                    result += &self.at(end, "Unexpected token []] found");
                }
                if let Some(fault) = self.scalar(at, item) {
                    result += &fault.lexical;
                }
                break;
            }
            result += &self.array_separator(at);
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
            "key with no value" => {
                let key = if word.is_empty() {
                    rest.chars().next()?.to_string().replace('\n', "␤")
                } else {
                    word.to_owned()
                };
                format!("Expecting `=` after a key instead of {key}")
            }
            "unclosed table" if rest.starts_with('\n') => {
                let mut report = self.at(at, "Unexpected token found `␤` (token: `newline`) while expecting `]` (token: `closebracket`)");
                let next = &rest[1..];
                if let Some((key, _)) = next.lines().next().unwrap_or("").split_once('=') {
                    let start = at + 1 + key.len() - key.trim_start().len();
                    report += &self.at(start, format!("Unexpected token found `{}` (token: `basickey`) while expecting token `newline`", key.trim()));
                    report += &self.assignment_tail(at + 1 + key.len())?;
                }
                return Some(report);
            }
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
                if rest.starts_with(['\n', '#']) {
                    return Some(self.at(
                        at + rest.find('\n')?,
                        "Unexpected token end-of-line found while expecting a value",
                    ));
                } else if !word.is_empty() {
                    if token.contains(char::is_whitespace) && in_array(table, at) {
                        if let Some(report) = self.adjacent_items(token, span.end) {
                            return Some(report);
                        }
                    }
                    if let Some(tail) = word
                        .strip_prefix("false")
                        .or_else(|| word.strip_prefix("true"))
                    {
                        if !tail.is_empty() && tail.bytes().all(|b| b.is_ascii_digit()) {
                            return Some(self.at(at + word.len() - tail.len(), format!("Unexpected token found `{tail}` (token: `integer`) while expecting token `newline`")));
                        }
                    }
                    format!("Unexpected token `{word}` for a value")
                } else {
                    return None;
                }
            }
            "unexpected leading zero" => return self.leading_zero(at),
            "invalid basic string" if rest.starts_with('\n') => {
                return Some(
                    self.at(at, "Invalid newline in a string")
                        + &self.at(at, "Invalid End-Of-File found on string literal"),
                );
            }
            "invalid basic string" if rest.starts_with(char::is_control) => {
                return Some(self.at(before.rfind('"')?, "Invalid control character found "))
            }
            "invalid comment character" => format!(
                "Invalid control character U+{:04X} in comment",
                rest.chars().next()? as u32
            ),
            "missing escaped value" => format!(
                r#"Unexpected escape character [{}] in string. Only b t n f r e \ " xHH u0000-uFFFF U00000000-UFFFFFFFF are allowed"#,
                rest.chars().next()?
            ),
            "invalid value" if before.ends_with("\\u") || before.ends_with("\\U") => {
                let raw = rest.get(..if before.ends_with("\\u") { 4 } else { 8 })?;
                return Some(self.at(at - 1, format!("Invalid Unicode scalar value [{raw}]")));
            }
            "unclosed array" => {
                let closing =
                    "Unexpected token `<eof>` (token: `Eof`). Expecting a closing `]` for an array";
                return Some(if self.text.trim_end().ends_with(['[', ',']) {
                    self.at(self.text.len(), "Unexpected token `<eof>` for a value")
                        + &self.at(0, closing)
                } else {
                    self.at(self.text.len(), closing)
                });
            }
            _ => return None,
        };
        Some(self.at(at, message))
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

fn events(text: &str) -> Vec<Event> {
    let tokens = Source::new(text).lex().into_vec();
    let mut events = Vec::with_capacity(tokens.len());
    // Use the same depth limit as the locked toml reader. DeTable below is
    // responsible for reporting parser errors, including depth failures.
    parse_document(&tokens, &mut RecursionGuard::new(&mut events, 80), &mut ());
    events
}

pub(super) fn parse(path: &str, text: &str) -> Result<Table> {
    let (table, mut errors) = DeTable::parse_recoverable(text);
    let mut lines = vec![0];
    lines.extend(text.match_indices('\n').map(|(i, _)| i + 1));
    let doc = Document { path, text, lines };
    let events = events(text);
    let mut syntax = Vec::new();
    let mut lexical = String::new();
    let mut diagnosed = Vec::new();
    for event in &events {
        if event.kind() != EventKind::Scalar || event.encoding().is_some() {
            continue;
        }
        let span = event.span().start()..event.span().end();
        if let Some(fault) = doc.scalar(span.start, &text[span.clone()]) {
            syntax.push((span.start, fault.syntax));
            lexical += &fault.lexical;
            diagnosed.push(span);
        }
    }
    if errors.is_empty() && diagnosed.is_empty() {
        return super::value::decode(path, text, table.into_inner());
    }
    // Keep recovered declarations for diagnostics only. Syntax errors come
    // first, followed by lexical errors, even for values shadowed by a duplicate.
    let table = table.get_ref();
    errors.sort_by_key(|e| e.span().map(|s| s.start));
    let duplicates: Vec<_> = errors
        .iter()
        .map(|e| {
            e.message() == "duplicate key" || e.message().starts_with("cannot extend value of type")
        })
        .collect();
    let validation = diagnosed.is_empty() && crate::policy::validation_only(&duplicates);
    let list = if validation {
        declarations::declarations(text, &events)
    } else {
        Vec::new()
    };
    let mut consumed = 0;
    for (error, duplicate) in errors.iter().zip(duplicates) {
        let at = error.span().map_or(0, |s| s.start);
        let covered = diagnosed.partition_point(|s| s.end < at);
        if duplicate != validation
            || at < consumed
            || diagnosed.get(covered).is_some_and(|s| s.start <= at)
        {
            continue;
        }
        let report = if duplicate {
            error
                .span()
                .and_then(|span| doc.duplicate(table, &list, span))
                .unwrap_or_else(|| error.to_string())
        } else if let Some((close, report)) = doc.inline_recovery(table, error) {
            consumed = close + 1;
            report
        } else {
            doc.diagnostic(table, error)
                .unwrap_or_else(|| error.to_string())
        };
        syntax.push((at, report));
    }
    syntax.sort_by_key(|(at, _)| *at);
    let mut detail = String::new();
    for (_, report) in syntax {
        detail += &report;
    }
    detail += &lexical;
    Err(invalid(path, format!("invalid TOML: {detail}")))
}
