//! Keep the scalar types used by the registry. The managed reader accepts
//! unsigned bit patterns as signed integers and preserves fractional digits
//! when a date/time appears in a rejected selector.
use super::{invalid, Result};
use toml::de::{DeTable, DeValue};

pub(super) type Table = toml::map::Map<String, Value>;

pub(super) enum Value {
    String(String),
    Boolean(bool),
    Integer(i64),
    Float(f64),
    Datetime(String),
    Array(Vec<Value>),
    Table(Table),
}

impl Value {
    pub(super) fn as_str(&self) -> Option<&str> {
        if let Self::String(s) = self {
            Some(s)
        } else {
            None
        }
    }
    pub(super) fn as_integer(&self) -> Option<i64> {
        if let Self::Integer(n) = self {
            Some(*n)
        } else {
            None
        }
    }
    pub(super) fn as_array(&self) -> Option<&[Value]> {
        if let Self::Array(a) = self {
            Some(a)
        } else {
            None
        }
    }
    pub(super) fn as_table(&self) -> Option<&Table> {
        if let Self::Table(t) = self {
            Some(t)
        } else {
            None
        }
    }
}

pub(super) fn decode(path: &str, text: &str, table: DeTable<'_>) -> Result<Table> {
    table
        .into_iter()
        .map(|(k, v)| Ok((k.into_inner().into_owned(), field(path, text, v)?)))
        .collect()
}

fn field(path: &str, text: &str, item: toml::Spanned<DeValue<'_>>) -> Result<Value> {
    let span = item.span();
    let bad = || invalid(path, "invalid TOML scalar");
    Ok(match item.into_inner() {
        DeValue::String(s) => Value::String(s.into_owned()),
        DeValue::Boolean(b) => Value::Boolean(b),
        DeValue::Integer(n) => {
            let integer = i64::from_str_radix(n.as_str(), n.radix())
                .or_else(|_| u64::from_str_radix(n.as_str(), n.radix()).map(|bits| bits as i64))
                .map_err(|_| bad())?;
            Value::Integer(integer)
        }
        DeValue::Float(f) => Value::Float(f.as_str().parse().map_err(|_| bad())?),
        DeValue::Datetime(mut stamp) => {
            let zone = stamp.offset.take();
            if let Some(t) = stamp.time.as_mut() {
                t.second.get_or_insert(0);
                t.nanosecond = None;
            }
            let mut display = stamp.to_string();
            if let Some((_, tail)) = text.get(span).ok_or_else(bad)?.split_once('.') {
                display.push('.');
                display.extend(tail.chars().take_while(char::is_ascii_digit));
            }
            if let Some(zone) = zone {
                display.push_str(&zone.to_string());
            }
            Value::Datetime(display)
        }
        DeValue::Array(a) => Value::Array(
            a.into_iter()
                .map(|v| field(path, text, v))
                .collect::<Result<_>>()?,
        ),
        DeValue::Table(t) => Value::Table(decode(path, text, t)?),
    })
}
