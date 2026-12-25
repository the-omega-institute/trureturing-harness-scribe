//! Inspect only unquoted scalar events. Checking numeric values after conversion
//! loses leading zeroes and misses values hidden by a duplicate declaration.
use super::Document;

pub(super) struct Fault {
    pub syntax: String,
    pub lexical: String,
}

impl Document<'_> {
    fn radix(&self, at: usize, token: &str) -> Option<Fault> {
        let prefix = token.get(..2)?;
        let (radix, kind, max, expect) = match prefix {
            "0b" | "0B" => (2, "binary", 64, "0 or 1"),
            "0o" | "0O" => (8, "octal", 21, "[0-7]"),
            "0x" | "0X" => (16, "hexadecimal", 16, "[0-9a-zA-Z]"),
            _ => return None,
        };
        let raw = &token[2..];
        let end = raw
            .find(|c: char| c != '_' && !c.is_digit(radix))
            .unwrap_or(raw.len());
        let (digits, tail) = raw.split_at(end);
        let width = crate::policy::digit_count(digits.as_bytes());
        let valid = crate::policy::radix_width(radix, width);
        let mut syntax = String::new();
        let letter = prefix.as_bytes()[1] as char;
        let mut lexical = String::new();
        if letter.is_ascii_uppercase() {
            lexical = self.at(
                at + 1,
                format!(
                    "Invalid capital {letter} for {kind}. Use `{}` instead.",
                    letter.to_ascii_lowercase()
                ),
            );
        }
        if digits.is_empty() || digits.ends_with('_') {
            syntax = self.at(
                at,
                format!("Unexpected token `{prefix}{digits}` for a value"),
            );
            let detail = if digits.is_empty() {
                format!(
                    "at least one {expect} after {}",
                    prefix.to_ascii_lowercase()
                )
            } else {
                format!("a {expect} after the last character")
            };
            lexical += &self.at(at, format!("Invalid {kind} integer. Expecting {detail}"));
        } else if digits.starts_with('_') || digits.contains("__") {
            lexical += &self.at(
                at,
                format!(
                    "An underscore must be surrounded by at least one {kind} digit on each side"
                ),
            );
        } else if !valid {
            lexical += &self.at(at, format!("Invalid size of {kind} integer. Expecting less than or equal {max} {kind} digits"));
        }
        if !tail.is_empty() {
            syntax += &self.trailing(at + 2 + end, tail);
        }
        (!syntax.is_empty() || !lexical.is_empty()).then_some(Fault { syntax, lexical })
    }

    fn trailing(&self, at: usize, tail: &str) -> String {
        let letters = tail.trim_end_matches(|c: char| c.is_ascii_digit());
        let kind = if tail.parse::<i64>().is_ok() {
            " (token: `integer`)"
        } else if letters.len() < tail.len() && self.text[at + tail.len()..].starts_with('\n') {
            return self.at(
                at,
                format!("Unexpected token found `{letters}` while expecting token `newline`"),
            ) + &self.at(at + tail.len(), "Expecting `=` after a key instead of ␤");
        } else {
            ""
        };
        self.at(
            at,
            format!("Unexpected token found `{tail}`{kind} while expecting token `newline`"),
        )
    }

    pub(super) fn scalar(&self, at: usize, token: &str) -> Option<Fault> {
        if token.contains(':') {
            if token
                .split_once('.')
                .is_some_and(|(_, tail)| tail.bytes().take_while(u8::is_ascii_digit).count() > 7)
            {
                return Some(Fault {
                    syntax: String::new(),
                    lexical: self.at(
                        at,
                        format!(
                            "Invalid format of date time/offset `{token}` not following RFC3339"
                        ),
                    ),
                });
            }
            return None;
        }
        if token.is_empty() || token.contains(char::is_whitespace) {
            return None;
        }
        if token
            .strip_prefix('0')
            .is_some_and(|t| t.starts_with(['x', 'X', 'o', 'O', 'b', 'B']))
        {
            return self.radix(at, token);
        }
        if let Some(tail) = token.strip_prefix('_').filter(|t| !t.is_empty()) {
            return Some(Fault {
                syntax: self.at(at, "Unexpected token `_` for a value")
                    + &self.trailing(at + 1, tail),
                lexical: String::new(),
            });
        }
        let unexpected = || self.at(at, format!("Unexpected token `{token}` for a value"));
        if matches!(token, "+" | "-") {
            return Some(Fault {
                syntax: unexpected(),
                lexical: String::new(),
            });
        }
        let digits = token.strip_prefix(['+', '-']).unwrap_or(token);
        if !digits.starts_with(|c: char| c.is_ascii_digit()) {
            return None;
        }
        let end = at + token.len();
        let mut syntax = String::new();
        let lexical = if digits.contains("__") || digits.ends_with('_') {
            let mut report = String::new();
            for (i, pair) in token.as_bytes().windows(2).enumerate() {
                if pair == b"__" {
                    report += &self.at(
                        at + i + 1,
                        "An underscore `_` must follow a digit and not another `_`",
                    );
                }
            }
            if digits.ends_with('_') {
                report += &self.at(end, "Missing a digit after a trailing underscore `_`");
            }
            report
        } else if digits.ends_with('.') {
            syntax = unexpected();
            self.at(end, "Expecting at least one digit after the float dot .")
        } else if digits.trim_end_matches(['+', '-']).ends_with(['e', 'E']) {
            syntax = unexpected();
            self.at(end, "Expecting at least one digit after the exponent")
        } else if digits.bytes().all(|b| b.is_ascii_digit() || b == b'_') {
            if digits.len() < 19 {
                return None;
            }
            let number = token.replace('_', "");
            if number.parse::<i64>().is_ok() || number.parse::<u64>().is_ok() {
                return None;
            }
            self.at(at, format!("Unable to parse integer `{number}`"))
        } else {
            let tail = digits.trim_start_matches(|c: char| c.is_ascii_digit());
            if !tail.starts_with(|c: char| c.is_ascii_alphabetic()) || tail.starts_with(['e', 'E'])
            {
                return None;
            }
            syntax = self.trailing(end - tail.len(), tail);
            String::new()
        };
        Some(Fault { syntax, lexical })
    }
}
