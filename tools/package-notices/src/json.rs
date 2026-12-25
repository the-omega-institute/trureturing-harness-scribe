//! Read JSON in byte order, including unselected manifest fields. The SDK
//! checks duplicate names after reading the root and before trailing data.
use anyhow::{anyhow, bail, Context, Result};
use serde_json::{Map, Number, Value};
use std::{fmt, fs, path::Path};

enum NameError {
    Duplicate(String),
    InvalidEncoding,
}

fn graph_field(key: &str) -> bool {
    matches!(key, "runtimeTarget" | "targets" | "libraries")
}

struct Reader<'a> {
    bytes: &'a [u8],
    pos: usize,
    name_error: Option<NameError>,
    invalid_text: bool,
    manifest: bool,
}

fn display(byte: u8) -> String {
    if byte.is_ascii_graphic() || byte == b' ' {
        char::from(byte).to_string()
    } else {
        format!("0x{byte:02X}")
    }
}

const OPEN: &str = "Expected depth to be zero at the end of the JSON payload. There is an open JSON object or array that should be closed.";
const STRING_END: &str = "Expected end of string, but instead reached end of data.";

impl<'a> Reader<'a> {
    fn error(&self, message: impl fmt::Display) -> anyhow::Error {
        let prefix = &self.bytes[..self.pos];
        let line = prefix.iter().filter(|&&b| b == b'\n').count();
        let column = prefix.iter().rev().take_while(|&&b| b != b'\n').count();
        anyhow!("{message} Path: $ | LineNumber: {line} | BytePositionInLine: {column}.")
    }

    fn peek(&self) -> Option<u8> {
        self.bytes.get(self.pos).copied()
    }

    fn take(&mut self, byte: u8) -> bool {
        if self.peek() != Some(byte) {
            return false;
        }
        self.pos += 1;
        true
    }

    fn space(&mut self) {
        while matches!(self.peek(), Some(b' ' | b'\t' | b'\r' | b'\n')) {
            self.pos += 1;
        }
    }

    fn read(mut self) -> Result<Value> {
        self.space();
        if self.peek().is_none() {
            return Err(self.error("The input does not contain any JSON tokens. Expected the input to start with a valid JSON token, when isFinalBlock is true."));
        }
        let value = self.value(0, true)?;
        if let Some(ref problem) = self.name_error {
            match problem {
                NameError::Duplicate(key) => {
                    bail!("Duplicate property '{key}' encountered during deserialization.")
                }
                NameError::InvalidEncoding => {
                    return Err(self.error(
                        "The JSON value could not be converted to System.Text.Json.JsonElement.",
                    ))
                }
            }
        }
        self.space();
        if let Some(b) = self.peek() {
            return Err(self.error(format_args!(
                "'{}' is invalid after a single JSON value. Expected end of data.",
                display(b)
            )));
        }
        if self.invalid_text {
            bail!("Invalid Unicode in selected JSON string.");
        }
        Ok(value)
    }

    fn value(&mut self, depth: usize, keep: bool) -> Result<Value> {
        match self.peek() {
            Some(b @ (b'{' | b'[')) => {
                let object = b == b'{';
                if depth == 64 {
                    let kind = if object { "object" } else { "array" };
                    return Err(self.error(format_args!("The maximum configured depth of 64 has been exceeded. Cannot read next JSON {kind}.")));
                }
                self.pos += 1;
                self.container(depth + 1, object, keep)
            }
            Some(b'"') => {
                let token = self.quoted()?;
                if keep {
                    if let Ok(text) = serde_json::from_slice(token) {
                        return Ok(Value::String(text));
                    }
                    // Finish syntax and name checks before requiring scalar text.
                    self.invalid_text = true;
                }
                Ok(Value::Null)
            }
            Some(b'-' | b'0'..=b'9') => self.number(depth),
            Some(b't') => self.literal("true", Value::Bool(true)),
            Some(b'f') => self.literal("false", Value::Bool(false)),
            Some(b'n') => self.literal("null", Value::Null),
            Some(b) => Err(self.error(format_args!(
                "'{}' is an invalid start of a value.",
                display(b)
            ))),
            None => Err(self.error(OPEN)),
        }
    }

    fn literal(&mut self, name: &str, value: Value) -> Result<Value> {
        for b in name.bytes() {
            if !self.take(b) {
                // The remaining input may include unrelated restore data.
                return Err(self.error(format_args!(
                    "Invalid JSON literal. Expected the literal '{name}'."
                )));
            }
        }
        Ok(value)
    }

    fn quoted(&mut self) -> Result<&'a [u8]> {
        let start = self.pos;
        self.pos += 1;
        while let Some(b) = self.peek() {
            match b {
                b'"' => {
                    self.pos += 1;
                    return Ok(&self.bytes[start..self.pos]);
                }
                b'\\' => {
                    self.pos += 1;
                    match self.peek() {
                        Some(b'u') => {
                            for _ in 0..4 {
                                self.pos += 1;
                                let digit = self.peek().ok_or_else(|| self.error(STRING_END))?;
                                if !digit.is_ascii_hexdigit() {
                                    return Err(self.error(format_args!("'{}' is not a hex digit following '\\u' within a JSON string. The string should be correctly escaped.", display(digit))));
                                }
                            }
                        }
                        Some(b'"' | b'\\' | b'/' | b'b' | b'f' | b'n' | b'r' | b't') => (),
                        Some(other) => return Err(self.error(format_args!("'{}' is an invalid escapable character within a JSON string. The string should be correctly escaped.", display(other)))),
                        None => return Err(self.error(STRING_END)),
                    }
                }
                0..=31 => {
                    let byte = display(b);
                    return Err(self.error(format_args!(
                        "'{byte}' is invalid within a JSON string. The string should be correctly escaped."
                    )));
                }
                _ => (),
            }
            self.pos += 1;
        }
        Err(self.error(STRING_END))
    }

    fn digits(&mut self, decimal: bool) -> Result<()> {
        let Some(first) = self.peek() else {
            return Err(self.error("Expected a digit ('0'-'9'), but instead reached end of data."));
        };
        if !first.is_ascii_digit() {
            let after = if decimal {
                "a decimal point ('.')"
            } else {
                "a sign character ('+' or '-')"
            };
            return Err(self.error(format_args!("'{}' is invalid within a number, immediately after {after}. Expected a digit ('0'-'9').", display(first))));
        }
        while matches!(self.peek(), Some(b'0'..=b'9')) {
            self.pos += 1;
        }
        Ok(())
    }

    fn number(&mut self, depth: usize) -> Result<Value> {
        let start = self.pos;
        self.take(b'-');
        if self.take(b'0') {
            if let Some(b @ b'0'..=b'9') = self.peek() {
                return Err(self.error(format_args!(
                    "Invalid leading zero before '{}'.",
                    display(b)
                )));
            }
        } else {
            self.digits(false)?;
        }
        let decimal = self.take(b'.');
        if decimal {
            self.digits(true)?;
        }
        let exponent = self.take(b'e') || self.take(b'E');
        if exponent {
            if !self.take(b'+') {
                self.take(b'-');
            }
            self.digits(false)?;
        }
        match self.peek() {
            Some(b' ' | b'\t' | b'\r' | b'\n' | b'}' | b']' | b',' | b'/') => (),
            None if depth == 0 => (),
            other => {
                let expected = if decimal && !exponent && other.is_some() {
                    "'E' or 'e'"
                } else {
                    "a delimiter"
                };
                let b = other.unwrap_or_else(|| self.bytes[self.pos - 1]);
                return Err(self.error(format_args!(
                    "'{}' is an invalid end of a number. Expected {expected}.",
                    display(b)
                )));
            }
        }
        // Parse a number token directly with arbitrary_precision. Objects with
        // serde_json's internal number key must remain ordinary JSON objects.
        let token = std::str::from_utf8(&self.bytes[start..self.pos])?;
        Ok(Value::Number(token.parse::<Number>()?))
    }

    fn key(&mut self) -> Result<&'a [u8]> {
        match self.peek() {
            Some(b'"') => (),
            Some(b) => {
                return Err(self.error(format_args!(
                    "'{}' is an invalid start of a property name. Expected a '\"'.",
                    display(b)
                )))
            }
            None => return Err(self.error(OPEN)),
        }
        let token = self.quoted()?;
        self.space();
        if !self.take(b':') {
            let b = self
                .peek()
                .ok_or_else(|| self.error("Expected a value, but instead reached end of data."))?;
            return Err(self.error(format_args!(
                "'{}' is invalid after a property name. Expected a ':'.",
                display(b)
            )));
        }
        self.space();
        Ok(token)
    }

    fn end_or_comma(&mut self, close: u8) -> Result<bool> {
        const AFTER_COMMA: &str =
            "Expected start of a property name or value, but instead reached end of data.";
        self.space();
        if self.take(close) {
            return Ok(true);
        }
        // A final comma without following whitespace is itself the error position.
        if &self.bytes[self.pos..] == b"," {
            return Err(self.error(AFTER_COMMA));
        }
        if !self.take(b',') {
            let b = self.peek().ok_or_else(|| self.error(OPEN))?;
            if matches!(b, b']' | b'}') {
                return Err(self.error(format_args!(
                    "'{}' is invalid without a matching open.",
                    display(b)
                )));
            }
            return Err(self.error(format_args!(
                "'{}' is invalid after a value. Expected either ',', '}}', or ']'.",
                display(b)
            )));
        }
        self.space();
        if self.peek().is_none() {
            return Err(self.error(AFTER_COMMA));
        }
        if self.peek() == Some(close) {
            let kind = if close == b'}' { "object" } else { "array" };
            return Err(self.error(format_args!("The JSON {kind} contains a trailing comma at the end which is not supported in this mode. Change the reader options.")));
        }
        Ok(false)
    }

    fn container(&mut self, depth: usize, object: bool, keep: bool) -> Result<Value> {
        let close = if object { b'}' } else { b']' };
        let mut fields = Map::new();
        let mut items = Vec::new();
        // Each object owns a pending name error. Only its first error can
        // become visible when the closing brace is reached.
        let mut name_error = None;
        let manifest_root = self.manifest && depth == 1;
        self.space();
        if !self.take(close) {
            loop {
                if object {
                    match serde_json::from_slice::<String>(self.key()?) {
                        Ok(key) => {
                            let value =
                                self.value(depth, keep && (!manifest_root || graph_field(&key)))?;
                            if fields.contains_key(&key) {
                                name_error.get_or_insert(NameError::Duplicate(key));
                            } else {
                                fields.insert(key, value);
                            }
                        }
                        Err(_) => {
                            name_error.get_or_insert(NameError::InvalidEncoding);
                            self.value(depth, false)?;
                        }
                    }
                } else {
                    let value = self.value(depth, keep)?;
                    if keep {
                        items.push(value);
                    }
                }
                if self.end_or_comma(close)? {
                    break;
                }
            }
        }
        // Nested objects finish first. A syntax failure anywhere in the root
        // still wins over every duplicate, including one in a closed object.
        if self.name_error.is_none() {
            self.name_error = name_error;
        }
        // Keep all names until validation finishes, even in ignored subtrees.
        if manifest_root {
            fields.retain(|key, _| graph_field(key));
        }
        Ok(if object { fields.into() } else { items.into() })
    }
}

fn read(bytes: &[u8], manifest: bool) -> Result<Value> {
    Reader {
        bytes,
        pos: 0,
        name_error: None,
        invalid_text: false,
        manifest,
    }
    .read()
}

fn contents(path: &Path) -> Result<Vec<u8>> {
    fs::read(path).with_context(|| format!("Cannot read {}", path.display()))
}

pub fn load(path: impl AsRef<Path>) -> Result<Value> {
    read(&contents(path.as_ref())?, false)
}

pub fn load_manifest(path: impl AsRef<Path>) -> Result<Value> {
    read(&contents(path.as_ref())?, true)
}

#[cfg(test)]
fn parse(bytes: &[u8]) -> Result<Value> {
    read(bytes, false)
}

pub fn object(value: &Value) -> Result<&Map<String, Value>> {
    value.as_object().context("Expected a JSON object.")
}

pub fn string(value: &Value) -> Result<&str> {
    value.as_str().context("Expected a JSON string.")
}

pub fn canonical(mut value: Value) -> Result<Vec<u8>> {
    value.sort_all_objects();
    Ok(serde_json::to_vec(&value)?)
}

#[test]
fn duplicate_escaped_names_inside_arrays_are_errors() {
    let err = parse(br#"[{"key":1,"k\u0065y":1}]"#).unwrap_err();
    assert_eq!(
        err.to_string(),
        "Duplicate property 'key' encountered during deserialization."
    );
}

#[test]
fn canonical_objects_ignore_order_but_preserve_types() -> Result<()> {
    let normal = canonical(parse(br#"{"nested":{"a":true,"b":"2"}}"#)?)?;
    assert_eq!(
        normal,
        canonical(parse(br#"{"nested": {"b":"2","a":true}}"#)?)?
    );
    assert_ne!(
        normal,
        canonical(parse(br#"{"nested":{"a":true,"b":2}}"#)?)?
    );
    Ok(())
}

#[test]
fn rejects_bom_and_excess_container_depth_with_byte_offsets() {
    assert_eq!(
        parse(b"\xef\xbb\xbf{}").unwrap_err().to_string(),
        "'0xEF' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: 0."
    );
    for n in [63, 64, 70] {
        let input = format!(r#"{{"aux":{}0{}}}"#, "[".repeat(n), "]".repeat(n));
        if n == 63 {
            assert!(parse(input.as_bytes()).is_ok());
        } else {
            assert_eq!(parse(input.as_bytes()).unwrap_err().to_string(),
              "The maximum configured depth of 64 has been exceeded. Cannot read next JSON array. Path: $ | LineNumber: 0 | BytePositionInLine: 70.");
        }
    }
    let input = format!("{{\n\"中文\": {}0{}", "{\"a\":".repeat(64), "}".repeat(65));
    assert_eq!(parse(input.as_bytes()).unwrap_err().to_string(),
      "The maximum configured depth of 64 has been exceeded. Cannot read next JSON object. Path: $ | LineNumber: 1 | BytePositionInLine: 325.");
    let escaped = format!(r#"{{"x":"\"{}","other": [1]}}"#, "[".repeat(66));
    assert!(parse(escaped.as_bytes()).is_ok());
}

#[test]
fn syntax_and_depth_follow_the_input_before_duplicate_validation() {
    let deep = format!("{}0{}", "[".repeat(64), "]".repeat(64));
    for (input, byte, pos) in [
        (r#"{"a":!}"#.to_owned(), '!', 5),
        (format!(r#"{{"a":!,"b":{deep}}}"#), '!', 5),
        (format!(r#"{{"a":[1,,2],"b":{deep}}}"#), ',', 8),
        (r#"{"k":1,"k":!}"#.to_owned(), '!', 11),
        (r#"{"k":1,"k":2,"x":!}"#.to_owned(), '!', 17),
    ] {
        assert_eq!(parse(input.as_bytes()).unwrap_err().to_string(),
            format!("'{byte}' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: {pos}."));
    }
    let error = |input: &str| parse(input.as_bytes()).unwrap_err().to_string();
    assert_eq!(error(&format!(r#"{{"a":1,"a":2,"b":{deep}}}"#)),
        "The maximum configured depth of 64 has been exceeded. Cannot read next JSON array. Path: $ | LineNumber: 0 | BytePositionInLine: 80.");
    assert_eq!(
        error(r#"{"k":1,"k":2}!"#),
        "Duplicate property 'k' encountered during deserialization."
    );
    assert_eq!(
        error(r#"{"k":1,"k":2,"nested":{"a":1,"\u0061":2}}"#),
        "Duplicate property 'a' encountered during deserialization."
    );
    assert_eq!(error(&format!(r#"{{"a":"\q","b":{deep}}}"#)),
        "'q' is an invalid escapable character within a JSON string. The string should be correctly escaped. Path: $ | LineNumber: 0 | BytePositionInLine: 7.");
    assert_eq!(
        error("{\r\n\"汉字\": !}"),
        "'!' is an invalid start of a value. Path: $ | LineNumber: 1 | BytePositionInLine: 10."
    );
}

#[test]
fn arbitrary_numbers_remain_numbers_and_object_keys_stay_keys() -> Result<()> {
    for n in [
        "1e308",
        "1e309",
        "1e400",
        "-1.1e-9999999999999999999",
        "999999999999999999999999999999999",
    ] {
        let input = format!(r#"{{"aux":{n}}}"#);
        let value = parse(input.as_bytes())?;
        assert!(value["aux"].is_number());
        assert_eq!(parse(&canonical(value.clone())?)?, value);
    }
    assert_ne!(parse(b"1e-400")?, parse(b"0")?);
    assert_ne!(
        parse(b"9007199254740992.01")?,
        parse(b"9007199254740992.02")?
    );
    let object = parse(br#"{"$serde_json::private::Number":"1e400"}"#)?;
    assert!(object.is_object());
    Ok(())
}

#[test]
fn unselected_manifest_fields_obey_syntax_and_name_checks() -> Result<()> {
    let manifest = |bytes: &[u8]| read(bytes, true);
    let graph = manifest(br#"{"libraries":{},"targets":{},"runtimeTarget":{}}"#)?;
    for aux in ["1e309", "1e400", "-1.125e99999999999999", r#""\ud800""#] {
        let input =
            format!(r#"{{"aux":{aux},"libraries":{{}},"targets":{{}},"runtimeTarget":{{}}}}"#);
        assert_eq!(manifest(input.as_bytes())?, graph);
    }
    assert_eq!(
        manifest(b"{\"aux\":\"\xff\",\"libraries\":{},\"targets\":{},\"runtimeTarget\":{}}")?,
        graph
    );
    let selected = manifest(br#"{"libraries":{"version":1e400}}"#)?;
    assert!(selected["libraries"]["version"].is_number());
    assert_ne!(selected, graph);

    for (input, expected) in [
        (r#"{"aux":{"a":0,"a":!}}"#, "'!' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: 18."),
        (r#"{"aux":[{"a":0,"\u0061":2}]}"#, "Duplicate property 'a' encountered during deserialization."),
        (r#"{"aux":{"a":0,"a":1},"z":!}"#, "'!' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: 25."),
        (r#"{"\ud800":1, "c":!}"#, "'!' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: 17."),
        (r#"{"\ud800":1}"#, "The JSON value could not be converted to System.Text.Json.JsonElement. Path: $ | LineNumber: 0 | BytePositionInLine: 12."),
    ] {
        assert_eq!(manifest(input.as_bytes()).unwrap_err().to_string(), expected);
    }
    Ok(())
}

#[test]
fn number_and_separator_errors_report_the_offending_byte() {
    for (input, pos, reason) in [
        (r#"{"a":01}"#,6,"Invalid leading zero before '1'."),
        (r#"{"a":1.}"#,7,"'}' is invalid within a number, immediately after a decimal point ('.'). Expected a digit ('0'-'9')."),
        (r#"{"a":1e+}"#,8,"'}' is invalid within a number, immediately after a sign character ('+' or '-'). Expected a digit ('0'-'9')."),
        (r#"{"a":1e400q}"#,10,"'q' is an invalid end of a number. Expected a delimiter."),
        (r#"{"a":1,"#,6,"Expected start of a property name or value, but instead reached end of data."),
        (r#"{"a":1, "#,8,"Expected start of a property name or value, but instead reached end of data."),
        (r#"{"a":1,}"#,7,"The JSON object contains a trailing comma at the end which is not supported in this mode. Change the reader options."),
        (r#"{"a":[1 2]}"#,8,"'2' is invalid after a value. Expected either ',', '}', or ']'."),
        (r#"{"a":tru}"#,8,"Invalid JSON literal. Expected the literal 'true'."),
        (r#"{"a":"\u0Z00"}"#,9,"'Z' is not a hex digit following '\\u' within a JSON string. The string should be correctly escaped."),
        (r#"{}]"#,2,"']' is invalid after a single JSON value. Expected end of data."),
    ] {
        assert_eq!(parse(input.as_bytes()).unwrap_err().to_string(),
            format!("{reason} Path: $ | LineNumber: 0 | BytePositionInLine: {pos}."),"{input}");
    }
}

#[test]
fn malformed_literals_never_echo_unrelated_data() {
    for (word, expected) in [("trX", "true"), ("faX", "false"), ("nuX", "null")] {
        let text = format!(r#"{{"a":{word},"later":"UNRELATED_TEST_MARKER"}}"#);
        let error = parse(text.as_bytes()).unwrap_err().to_string();
        assert!(!error.contains("UNRELATED_TEST_MARKER"));
        assert_eq!(error, format!("Invalid JSON literal. Expected the literal '{expected}'. Path: $ | LineNumber: 0 | BytePositionInLine: 7."));
    }
}
