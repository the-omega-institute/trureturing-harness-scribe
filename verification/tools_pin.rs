//! Decode revision-owned Tools pins in the bundled planner executable.
use crate::bytes::same;
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;
#[cfg(verus_keep_ghost)]
use vstd::string::StringSliceAdditionalSpecFns;

struct Document {
    opening: char,
    fields: Vec<Member>,
    trailing: usize,
}

struct Member {
    name: Vec<u8>,
    text: Option<Vec<u8>>,
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn complete(doc: Option<Document>) -> bool {
        doc.is_some() && doc.unwrap().opening == '{' && doc.unwrap().trailing == 0
    }

    spec fn lower_hex(c: u8) -> bool {
        48 <= c <= 57 || 97 <= c <= 102
    }

    spec fn valid(s: Seq<u8>) -> bool {
        s.len() == 64 && forall|i: int| 0 <= i < s.len() ==> lower_hex(#[trigger] s[i])
    }

    spec fn named(m: Member) -> bool {
        m.name@ == "sha256".spec_bytes()
    }

    spec fn selected(fields: Seq<Member>, i: int) -> bool {
        0 <= i < fields.len() && named(fields[i])
        && (forall|j: int| i < j < fields.len() ==> !named(#[trigger] fields[j]))
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures ok == valid(s@)))]
fn valid_digest(s: &[u8]) -> bool {
    if s.len() != 64 {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= s.len(), forall|j: int| 0 <= j < i ==> lower_hex(#[trigger] s@[j]),
        decreases s.len() - i,
    ))]
    while i < s.len() {
        let c = s[i];
        if !matches!(c, 48..=57 | 97..=102) {
            return false;
        }
        i += 1;
    }
    true
}

// GetProperty resolves the last exact name, including an escaped spelling.
// A non-string or invalid final member must hide any earlier valid value.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result.is_some() == (exists|j: int| #[trigger] selected(fields@, j)
        && fields@[j].text.is_some() && valid(fields@[j].text.unwrap()@)),
    forall|j: int| #[trigger] selected(fields@, j) && result.is_some() ==>
        fields@[j].text.is_some() && result.unwrap()@ == fields@[j].text.unwrap()@,
))]
fn select(fields: &[Member]) -> Option<&[u8]> {
    let mut i = fields.len();
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= fields.len(),
            forall|j: int| i <= j < fields.len() ==> !named(#[trigger] fields@[j]),
        decreases i,
    ))]
    while i > 0 {
        i -= 1;
        let member = &fields[i];
        if same(member.name.as_slice(), "sha256".as_bytes()) {
            #[cfg(verus_keep_ghost)]
            proof! {
                assert(selected(fields@, i as int));
                assert forall|j: int| #[trigger] selected(fields@, j) implies j == i by {
                    if j < i { assert(named(fields@[i as int])); }
                }
            }
            return match &member.text {
                Some(s) if valid_digest(s.as_slice()) => Some(s.as_slice()),
                _ => None,
            };
        }
    }
    None
}

// The helper returns a fixed-width binary reply. Even a transport error cannot
// introduce a path separator into the filename constructed from that reply.
#[cfg(verus_keep_ghost)]
verus! {
    spec fn nibble(c: u8) -> int {
        if c <= 57 { c - 48 } else { c - 87 }
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(n => requires lower_hex(c),
    ensures n == nibble(c) && n <= 15))]
fn value(c: u8) -> u8 {
    if c <= 57 {
        c - 48
    } else {
        c - 87
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(bytes => requires valid(s@),
    ensures bytes.len() == 32, forall|j: int| 0 <= j < 32 ==>
        #[trigger] bytes@[j] == 16 * nibble(s@[2 * j]) + nibble(s@[2 * j + 1])))]
fn decode(s: &[u8]) -> Vec<u8> {
    let mut bytes = Vec::new();
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= 32, valid(s@), bytes.len() == i,
            forall|j: int| 0 <= j < i ==>
                #[trigger] bytes@[j] == 16 * nibble(s@[2 * j]) + nibble(s@[2 * j + 1]),
        decreases 32 - i,
    ))]
    while i < 32 {
        bytes.push(16 * value(s[2 * i]) + value(s[2 * i + 1]));
        i += 1;
    }
    bytes
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result.is_some() ==> result.unwrap().len() == 32,
    result.is_some() == (complete(doc) && (exists|j: int|
        #[trigger] selected(doc.unwrap().fields@, j)
        && doc.unwrap().fields@[j].text.is_some()
        && valid(doc.unwrap().fields@[j].text.unwrap()@))),
    forall|j: int| #[trigger] selected(doc.unwrap().fields@, j) && result.is_some() ==>
        doc.unwrap().fields@[j].text.is_some() && result.unwrap().len() == 32
        && (forall|i: int| 0 <= i < 32 ==> #[trigger] result.unwrap()@[i] ==
            16 * nibble(doc.unwrap().fields@[j].text.unwrap()@[2 * i])
            + nibble(doc.unwrap().fields@[j].text.unwrap()@[2 * i + 1])),
))]
fn decision(doc: Option<Document>) -> Option<Vec<u8>> {
    let object = doc?;
    if object.opening != '{' || object.trailing != 0 {
        return None;
    }
    Some(decode(select(object.fields.as_slice())?))
}

// This module is compiled into the same standalone helper on all three platforms.
// Retain root fields in order. Validate skipped values without numeric conversion.
mod json {
    use super::{Document, Member};
    #[cfg(verus_keep_ghost)]
    use vstd::prelude::*;

    #[cfg(verus_keep_ghost)]
    verus! {
        spec fn digit(c: u8) -> int {
            if 48 <= c <= 57 { c - 48 }
            else if 65 <= c <= 70 { c - 55 }
            else if 97 <= c <= 102 { c - 87 }
            else { -1 }
        }

        spec fn escaped(s: Seq<u8>) -> int
            recommends s.len() >= 4
        {
            let n = 4096 * digit(s[0]) + 256 * digit(s[1]) + 16 * digit(s[2]) + digit(s[3]);
            if n < 128 { n } else { 255 }
        }
    }

    struct Cursor<'a>(&'a [u8]);

    impl Cursor<'_> {
        #[cfg_attr(verus_keep_ghost, verus_spec(c => ensures
            (self.0.len() == 0 ==> c == '\0'),
            (self.0.len() > 0 ==> c == self.0@[0] as char),
        ))]
        fn peek(&self) -> char {
            if self.0.is_empty() {
                '\0'
            } else {
                self.0[0] as char
            }
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r => ensures
            r.is_some() == (old(self).0.len() > 0),
            r.is_some() ==> r.unwrap() == old(self).0@[0] as char
                && self.0@ == old(self).0@.drop_first(),
            r.is_none() ==> self.0@ == old(self).0@,
        ))]
        fn next(&mut self) -> Option<char> {
            if self.0.is_empty() {
                return None;
            }
            let (first, rest) = self.0.split_at(1);
            self.0 = rest;
            Some(first[0] as char)
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
            ok == (old(self).0.len() > 0 && old(self).0@[0] as char == c),
            ok ==> self.0@ == old(self).0@.drop_first(),
            !ok ==> self.0@ == old(self).0@,
        ))]
        fn eat(&mut self, c: char) -> bool {
            !self.0.is_empty() && self.peek() == c && self.next().is_some()
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(ensures self.0.len() <= old(self).0.len()))]
        fn whitespace(&mut self) {
            #[cfg_attr(verus_keep_ghost, verus_spec(
                invariant self.0.len() <= old(self).0.len(),
                decreases self.0.len(),
            ))]
            while matches!(self.peek(), ' ' | '\t' | '\n' | '\r') {
                self.next();
            }
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r => ensures
            self.0.len() <= old(self).0.len(),
            r.is_some() == (old(self).0.len() > 0 && digit(old(self).0@[0]) >= 0),
            r.is_some() ==> r.unwrap() == digit(old(self).0@[0]) && r.unwrap() < 16
                && self.0@ == old(self).0@.drop_first(),
        ))]
        fn hex_digit(&mut self) -> Option<u32> {
            let c = self.next()?;
            match c {
                '0'..='9' => Some(c as u32 - 48),
                'a'..='f' => Some(c as u32 - 87),
                'A'..='F' => Some(c as u32 - 55),
                _ => None,
            }
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r => ensures
            self.0.len() <= old(self).0.len(),
            r.is_some() == (old(self).0.len() >= 4
                && digit(old(self).0@[0]) >= 0 && digit(old(self).0@[1]) >= 0
                && digit(old(self).0@[2]) >= 0 && digit(old(self).0@[3]) >= 0),
            r.is_some() ==> old(self).0.len() == self.0.len() + 4
                && r.unwrap() == escaped(old(self).0@),
        ))]
        fn unicode_escape(&mut self) -> Option<u8> {
            let code = self.hex_digit()? * 4096
                + self.hex_digit()? * 256
                + self.hex_digit()? * 16
                + self.hex_digit()?;
            // Non-ASCII units cannot equal an ASCII key or a hexadecimal digit.
            Some(if code >= 128 { 255 } else { code as u8 })
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r => ensures
            self.0.len() <= old(self).0.len(),
            r.is_some() ==> self.0.len() + 2 <= old(self).0.len(),
        ))]
        fn string(&mut self, retain: bool) -> Option<Vec<u8>> {
            if !self.eat('"') {
                return None;
            }
            let mut text = Vec::new();
            #[cfg_attr(verus_keep_ghost, verus_spec(
                invariant self.0.len() < old(self).0.len(),
                decreases self.0.len(),
            ))]
            loop {
                let byte = match self.next()? {
                    '"' => return Some(text),
                    '\0'..='\u{1f}' => return None,
                    '\\' => match self.next()? {
                        'u' => self.unicode_escape()?,
                        c @ ('"' | '\\' | '/') => c as u8,
                        'b' => 8,
                        'f' => 12,
                        'n' => 10,
                        'r' => 13,
                        't' => 9,
                        _ => return None,
                    },
                    c => c as u8,
                };
                if retain {
                    text.push(byte);
                }
            }
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r => ensures
            self.0.len() <= old(self).0.len(),
            r.is_some() ==> self.0.len() < old(self).0.len(),
        ))]
        #[expect(
            clippy::manual_is_ascii_check,
            reason = "Verus does not support char::is_ascii_digit"
        )]
        fn digits(&mut self) -> Option<()> {
            if !matches!(self.peek(), '0'..='9') {
                return None;
            }
            self.next();
            #[cfg_attr(verus_keep_ghost, verus_spec(
                invariant self.0.len() < old(self).0.len(),
                decreases self.0.len(),
            ))]
            while matches!(self.peek(), '0'..='9') {
                self.next();
            }
            Some(())
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r => ensures
            self.0.len() <= old(self).0.len(),
            r.is_some() ==> self.0.len() < old(self).0.len(),
        ))]
        fn number(&mut self) -> Option<()> {
            self.eat('-');
            if !self.eat('0') {
                self.digits()?;
            }
            if self.eat('.') {
                self.digits()?;
            }
            if self.eat('e') || self.eat('E') {
                if !self.eat('+') {
                    self.eat('-');
                }
                self.digits()?;
            }
            Some(())
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r =>
            requires depth <= 64,
            ensures self.0.len() <= old(self).0.len(),
                r.is_some() ==> self.0.len() < old(self).0.len(),
            decreases 65 - depth, 0int,
        ))]
        fn value(&mut self, depth: usize) -> Option<()> {
            self.whitespace();
            let ok = match self.peek() {
                '{' | '[' => {
                    let mut ignored = Vec::new();
                    return self.container(depth + 1, &mut ignored);
                }
                '"' => {
                    self.string(false)?;
                    true
                }
                't' => self.eat('t') && self.eat('r') && self.eat('u') && self.eat('e'),
                'f' => {
                    self.eat('f')
                        && self.eat('a')
                        && self.eat('l')
                        && self.eat('s')
                        && self.eat('e')
                }
                'n' => self.eat('n') && self.eat('u') && self.eat('l') && self.eat('l'),
                _ => return self.number(),
            };
            if ok {
                Some(())
            } else {
                None
            }
        }

        #[cfg_attr(verus_keep_ghost, verus_spec(r =>
            requires depth <= 65,
            ensures self.0.len() <= old(self).0.len(),
                r.is_some() ==> depth <= 64 && self.0.len() + 2 <= old(self).0.len(),
                depth != 1 ==> fields@ == old(fields)@,
            decreases 65 - depth, 1int,
        ))]
        fn container(&mut self, depth: usize, fields: &mut Vec<Member>) -> Option<()> {
            if depth > 64 {
                return None;
            }
            let object = match self.next()? {
                '{' => true,
                '[' => false,
                _ => return None,
            };
            let end = if object { '}' } else { ']' };
            self.whitespace();
            if self.eat(end) {
                return Some(());
            }
            #[cfg_attr(verus_keep_ghost, verus_spec(
                invariant self.0.len() < old(self).0.len(), depth <= 64,
                    depth != 1 ==> fields@ == old(fields)@,
                decreases self.0.len(),
            ))]
            loop {
                if object {
                    let name = self.string(depth == 1)?;
                    self.whitespace();
                    if !self.eat(':') {
                        return None;
                    }
                    self.whitespace();
                    let text = if depth == 1 && self.peek() == '"' {
                        Some(self.string(true)?)
                    } else {
                        self.value(depth)?;
                        None
                    };
                    if depth == 1 {
                        fields.push(Member { name, text });
                    }
                } else {
                    self.value(depth)?;
                }
                self.whitespace();
                if self.eat(end) {
                    return Some(());
                }
                if !self.eat(',') {
                    return None;
                }
                self.whitespace();
            }
        }
    }

    #[cfg_attr(verus_keep_ghost, verus_spec(r => ensures
        r.is_some() ==> r.unwrap().trailing < input.len(),
    ))]
    pub(super) fn parse(input: &[u8]) -> Option<Document> {
        let mut cursor = Cursor(input);
        cursor.whitespace();
        let opening = cursor.peek();
        let mut fields = Vec::new();
        if matches!(opening, '{' | '[') {
            cursor.container(1, &mut fields)?;
        } else {
            cursor.value(0)?;
        }
        cursor.whitespace();
        Some(Document {
            opening,
            fields,
            trailing: cursor.0.len(),
        })
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(r => ensures r.is_some() ==> r.unwrap().len() == 32))]
pub(super) fn read(input: &str) -> Option<Vec<u8>> {
    decision(json::parse(input.as_bytes()))
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use crate::read_pin as read;

    const DIGEST: &str = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    const PIN: &str =
        r#"{"sha256":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}"#;

    #[test]
    fn refuses_non_object_observations() {
        let mut record = super::json::parse(PIN.as_bytes()).expect("object");
        record.opening = '[';
        assert!(super::decision(Some(record)).is_none());
    }

    #[test]
    fn returns_the_selected_bytes() {
        let expected = [0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef].repeat(4);
        assert_eq!(read(PIN.as_bytes()), Some(expected.clone()));
        let escaped = PIN
            .replace("sha256", r"\u0073ha\u003256")
            .replace('f', r"\u0066");
        assert_eq!(read(escaped.as_bytes()), Some(expected));
    }

    #[test]
    fn last_decoded_root_name_wins() {
        let expected = Some(vec![0x11; 32]);
        let second = "1".repeat(64);
        let json = format!(
            r#"{{"sha256":"{DIGEST}","\u0073ha256":"{second}","SHA256":false,"nested":{PIN}}}"#
        );
        assert_eq!(read(json.as_bytes()), expected);
        for bad in ["null", "0", "true", "false", "{}", "[]", "\"bad\""] {
            let before = format!(r#"{{"sha256":{bad},"sha256":"{second}"}}"#);
            let after = format!(r#"{{"sha256":"{second}","sha256":{bad}}}"#);
            assert_eq!(read(before.as_bytes()), expected);
            assert_eq!(read(after.as_bytes()), None);
        }
        for name in ["SHA256", "sha256 ", "sha256\\u0000", "sha256x", " sha256"] {
            assert_eq!(read(PIN.replace("sha256", name).as_bytes()), None);
        }
    }

    #[test]
    fn digest_needs_all_64_lower_hex_digits() {
        for bad in [
            "g", "F", "/", ":", "\u{0661}", "\\u0000", "\\udfff", "", "aa",
        ] {
            for i in 0..64 {
                let mut digest = DIGEST.to_owned();
                digest.replace_range(i..i + 1, bad);
                assert_eq!(read(PIN.replace(DIGEST, &digest).as_bytes()), None);
            }
        }
    }

    #[test]
    fn consumes_the_complete_document() {
        for invalid in ["", "null", "[]", "{}", "{", r#"{"sha256":"#, "[true]", "1"] {
            assert_eq!(read(invalid.as_bytes()), None);
        }
        for extra in [PIN, "{}", "\0", "/* comment */", ",", "\u{feff}"] {
            assert_eq!(read(format!("{PIN}{extra}").as_bytes()), None);
            assert_eq!(read(format!("{extra}{PIN}").as_bytes()), None);
        }
        for invalid in [
            "00",
            "+1",
            ".1",
            "2.",
            "1e",
            "-2e+-1",
            "True",
            "nulle",
            "[]false",
            "[1,]",
            "[,1]",
            r#"{"x":2,}"#,
            r#""\q""#,
            r#""\u0g00""#,
            "\"\n\"",
        ] {
            let json = format!(r#"{{"sha256":"{DIGEST}","extra":{invalid}}}"#);
            assert_eq!(read(json.as_bytes()), None, "{invalid}");
        }
        let padded = format!(" \t{PIN}\r\n");
        assert!(read(padded.as_bytes()).is_some());
        let mut malformed = format!(r#"{{"extra":"x","sha256":"{DIGEST}"}}"#).into_bytes();
        malformed[10] = 0xff;
        assert_eq!(read(&malformed), None);
    }

    #[test]
    fn ignores_unrelated_values_without_numeric_or_small_input_limits() {
        let large = "x".repeat(4 * 1024 * 1024 + 1);
        let json = format!(
            r#"{{"a":["{large}",false,null,0,-0.012E+9,1e999999,{{"sha256":null}}],"sha256":"{DIGEST}","b":"\ud800"}}"#
        );
        assert!(read(json.as_bytes()).is_some());
    }

    #[test]
    fn nested_members_never_supply_a_root_digest() {
        for wrapped in [
            format!("[{PIN}]"),
            format!(r#"{{"outer":{PIN}}}"#),
            format!(r#"{{"sha256":[{PIN}]}}"#),
        ] {
            assert_eq!(read(wrapped.as_bytes()), None);
        }
    }

    #[test]
    fn counts_the_root_in_the_depth_limit() {
        for depth in [63, 64] {
            let json = format!(
                r#"{{"sha256":"{DIGEST}","a":{}0{}}}"#,
                "[".repeat(depth),
                "]".repeat(depth)
            );
            assert_eq!(read(json.as_bytes()).is_some(), depth == 63);
        }
    }
}
