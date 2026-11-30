// The Truth wire format orders UTF-16 code units, includes one space after
// separators and uses the pinned SDK's relaxed JSON escaping.
use serde_json::Value;
use std::cmp::Ordering;
use std::fmt::Write;
const ALLOWED_BMP: &[u8; 8192] = include_bytes!("relaxed-json-bmp.bin");

pub fn ordinal(left: &str, right: &str) -> Ordering {
    left.encode_utf16().cmp(right.encode_utf16())
}

fn escape(text: &str, out: &mut String) {
    out.push('"');
    for c in text.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            '\u{0008}' => out.push_str("\\b"),
            '\u{000C}' => out.push_str("\\f"),
            ' ' => out.push(c),
            c if c as u32 > 0xFFFF
                || ALLOWED_BMP[c as usize / 8] & (1 << (c as usize % 8)) == 0 =>
            {
                for unit in c.encode_utf16(&mut [0; 2]) {
                    write!(out, "\\u{unit:04X}").unwrap();
                }
            }
            c => out.push(c),
        }
    }
    out.push('"');
}

fn write_value(value: &Value, out: &mut String) {
    match value {
        Value::Null => out.push_str("null"),
        Value::Bool(b) => out.push_str(if *b { "true" } else { "false" }),
        Value::Number(n) => write!(out, "{n}").unwrap(),
        Value::String(text) => escape(text, out),
        Value::Array(items) => {
            out.push('[');
            for (index, item) in items.iter().enumerate() {
                if index != 0 {
                    out.push_str(", ");
                }
                write_value(item, out);
            }
            out.push(']');
        }
        Value::Object(fields) => {
            out.push('{');
            let mut fields: Vec<_> = fields.iter().collect();
            fields.sort_unstable_by(|(a, _), (b, _)| ordinal(a, b));
            for (index, (key, item)) in fields.into_iter().enumerate() {
                if index != 0 {
                    out.push_str(", ");
                }
                escape(key, out);
                out.push_str(": ");
                write_value(item, out);
            }
            out.push('}');
        }
    }
}

pub fn bytes(value: &Value) -> Vec<u8> {
    let mut text = String::new();
    write_value(value, &mut text);
    text.push('\n');
    text.into_bytes()
}
