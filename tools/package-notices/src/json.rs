//! Reject repeated decoded property names before serde_json can collapse them.
use anyhow::{Context, Result};
use serde::de::{self, Deserialize, Deserializer, MapAccess, SeqAccess, Visitor};
use serde_json::{Map, Value};
use std::{fmt, fs, path::Path};

struct Unique(Value);

impl<'de> Deserialize<'de> for Unique {
    fn deserialize<D: Deserializer<'de>>(de: D) -> Result<Self, D::Error> {
        de.deserialize_any(JsonVisitor).map(Self)
    }
}

struct JsonVisitor;
impl<'de> Visitor<'de> for JsonVisitor {
    type Value = Value;
    fn expecting(&self, f: &mut fmt::Formatter) -> fmt::Result {
        f.write_str("a JSON value")
    }
    fn visit_map<A: MapAccess<'de>>(self, mut map: A) -> Result<Value, A::Error> {
        let mut fields = Map::new();
        while let Some(key) = map.next_key::<String>()? {
            if fields.contains_key(&key) {
                return Err(de::Error::custom(format!(
                    "Duplicate property '{key}' encountered during deserialization."
                )));
            }
            fields.insert(key, map.next_value::<Unique>()?.0);
        }
        Ok(fields.into())
    }
    fn visit_seq<A: SeqAccess<'de>>(self, mut seq: A) -> Result<Value, A::Error> {
        let mut items = Vec::new();
        while let Some(item) = seq.next_element::<Unique>()? {
            items.push(item.0);
        }
        Ok(items.into())
    }
    fn visit_bool<E>(self, v: bool) -> Result<Value, E> {
        Ok(v.into())
    }
    fn visit_i64<E>(self, v: i64) -> Result<Value, E> {
        Ok(v.into())
    }
    fn visit_u64<E>(self, v: u64) -> Result<Value, E> {
        Ok(v.into())
    }
    fn visit_f64<E>(self, v: f64) -> Result<Value, E> {
        Ok(v.into())
    }
    fn visit_str<E>(self, v: &str) -> Result<Value, E> {
        Ok(v.into())
    }
    fn visit_unit<E>(self) -> Result<Value, E> {
        Ok(Value::Null)
    }
}

fn parse(bytes: &[u8]) -> Result<Value> {
    match serde_json::from_slice::<Unique>(bytes.strip_prefix(b"\xef\xbb\xbf").unwrap_or(bytes)) {
        Ok(value) => Ok(value.0),
        Err(e) => {
            let message = e.to_string();
            if message.starts_with("Duplicate property '") {
                if let Some((reason, _)) = message.rsplit_once(" at line ") {
                    anyhow::bail!("{reason}");
                }
            }
            Err(e.into())
        }
    }
}

pub fn load(path: impl AsRef<Path>) -> Result<Value> {
    let path = path.as_ref();
    parse(&fs::read(path).with_context(|| format!("Cannot read {}", path.display()))?)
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
