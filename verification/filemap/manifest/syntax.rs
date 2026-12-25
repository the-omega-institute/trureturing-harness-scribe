//! Keep the command's original positions and diagnostics for the common
//! lexical errors. Unknown parser errors retain their source location.
use super::invalid;

fn position(prefix: &str) -> (usize, usize) {
    let line = prefix.bytes().filter(|c| *c == b'\n').count() + 1;
    let column = prefix
        .rsplit('\n')
        .next()
        .unwrap_or("")
        .encode_utf16()
        .count()
        + 1;
    (line, column)
}

fn diagnostic(path: &str, text: &str, error: &toml::de::Error) -> Option<String> {
    let span = error.span()?;
    let prefix = text.get(..span.start)?;
    let rest = text.get(span.start..)?;
    let (line, column) = position(prefix);
    let here = format!("{path}({line},{column}) : error : ");
    let word = rest
        .split(|c: char| !c.is_ascii_alphanumeric() && c != '-' && c != '_')
        .next()?;
    let reason = error.message();
    let message = if reason.starts_with("key with no value") {
        let token = if !word.is_empty() {
            word.to_owned()
        } else {
            rest.chars().next()?.to_string().replace('\n', "␤")
        };
        format!("Expecting `=` after a key instead of {token}")
    } else if reason.starts_with("unclosed table") && rest.starts_with('\n') {
        "Unexpected token found `␤` (token: `newline`) while expecting `]` (token: `closebracket`)"
            .into()
    } else if reason.starts_with("string values must be quoted")
        || reason.starts_with("invalid float")
        || reason.starts_with("invalid boolean")
    {
        if rest.starts_with('\n') {
            "Unexpected token end-of-line found while expecting a value".into()
        } else if !word.is_empty() {
            format!("Unexpected token `{word}` for a value")
        } else {
            return None;
        }
    } else if reason.starts_with("invalid basic string") && rest.starts_with('\n') {
        format!("Invalid newline in a string\n{here}Invalid End-Of-File found on string literal")
    } else if reason.starts_with("unclosed array") {
        let eof = text.lines().count() + 1;
        let closing =
            "Unexpected token `<eof>` (token: `Eof`). Expecting a closing `]` for an array";
        return Some(if text.trim_end().ends_with(['[', ',']) {
            format!("{path}({eof},1) : error : Unexpected token `<eof>` for a value\n{path}(1,1) : error : {closing}\n")
        } else {
            format!("{path}({eof},1) : error : {closing}\n")
        });
    } else if reason == "duplicate key" && !word.is_empty() {
        let (i, source) = prefix
            .lines()
            .enumerate()
            .filter(|(_, s)| s.split_once('=').is_some_and(|(k, _)| k.trim() == word))
            .last()?;
        let start = source.len() - source.trim_start().len();
        let first = i + 1;
        let col = start + 1;
        format!("The key `{word}` is already defined at ({first},{col}) with `{}` and cannot be redefined",source.trim())
    } else {
        return None;
    };
    Some(format!("{here}{message}\n"))
}

pub(super) fn syntax(path: &str, text: &str, error: toml::de::Error) -> String {
    let detail = diagnostic(path, text, &error).unwrap_or_else(|| error.to_string());
    invalid(path, format!("invalid TOML: {detail}"))
}
