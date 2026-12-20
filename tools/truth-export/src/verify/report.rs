//! Hash the original bytes while reading one Inspector module at a time.
use super::Result;
use serde::{
    de::{self, DeserializeSeed, IgnoredAny, MapAccess, SeqAccess, Visitor},
    Deserialize, Deserializer,
};
use sha2::{Digest, Sha256};
use std::{
    collections::{HashMap, HashSet},
    fmt,
    io::{self, BufReader, Read},
};

pub type Identity = (String, String);
pub type Addresses = HashMap<String, HashMap<Identity, String>>;
struct Hashed<R>(R, Sha256);
impl<R: Read> Read for Hashed<R> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let n = self.0.read(buf)?;
        self.1.update(&buf[..n]);
        Ok(n)
    }
}
pub fn hash_file(mut r: impl Read) -> Result<String> {
    let mut hash = Sha256::new();
    io::copy(&mut r, &mut hash)?;
    Ok(format!("sha256:{:x}", hash.finalize()))
}

// Require objects and reject duplicate or null recognized fields, but ignore
// unrelated Inspector data without allocating its arrays or source text.
macro_rules! fields {
    ($ty:ident,$($key:ident : $item:ty),*)=>{
        #[derive(Default)]
        struct $ty { $( $key:Option<$item>, )* }
        impl<'de> Deserialize<'de> for $ty {
            fn deserialize<D:Deserializer<'de>>(d:D)->std::result::Result<Self,D::Error>{
                struct Object;
                impl<'de> Visitor<'de> for Object{
                    type Value=$ty;
                    fn expecting(&self,f:&mut fmt::Formatter)->fmt::Result{f.write_str(stringify!($ty))}
                    fn visit_map<M:MapAccess<'de>>(self,mut map:M)->std::result::Result<$ty,M::Error>{
                        let mut row=$ty::default();
                        while let Some(key)=map.next_key::<String>()?{
                            match key.as_str(){
                                $(stringify!($key)=>{
                                    if row.$key.is_some(){return Err(de::Error::duplicate_field(stringify!($key)))}
                                    row.$key=Some(map.next_value()?);
                                })*
                                _=>{map.next_value::<IgnoredAny>()?;}
                            }
                        }
                        Ok(row)
                    }
                }
                d.deserialize_map(Object)
            }
        }
    }
}
fields!(Declaration,name_key:String,kind:String,type_sha256:String);
fields!(Module,source_path:String,module:String,declarations:Vec<Declaration>);

struct Modules<'a>(&'a Addresses);
impl<'de> DeserializeSeed<'de> for Modules<'_> {
    type Value = bool;
    fn deserialize<D: Deserializer<'de>>(self, d: D) -> std::result::Result<bool, D::Error> {
        d.deserialize_seq(self)
    }
}
impl<'de> Visitor<'de> for Modules<'_> {
    type Value = bool;
    fn expecting(&self, f: &mut fmt::Formatter) -> fmt::Result {
        f.write_str("report modules")
    }
    fn visit_seq<S: SeqAccess<'de>>(self, mut modules: S) -> std::result::Result<bool, S::Error> {
        let mut seen = HashSet::new();
        while let Some(row) = modules.next_element::<Module>()? {
            let (Some(path), Some(name), Some(declarations)) =
                (row.source_path, row.module, row.declarations)
            else {
                return Ok(false);
            };
            let Some(expected) = self.0.get(&path) else {
                continue;
            };
            if !seen.insert(path.clone())
                || path
                    .strip_suffix(".lean")
                    .map(|p| p.replace('/', "."))
                    .as_ref()
                    != Some(&name)
            {
                return Ok(false);
            }
            let mut found = HashSet::new();
            for decl in declarations {
                if let (Some(k), Some(kind)) = (decl.name_key, decl.kind) {
                    let id = (k, kind);
                    if let Some(address) = expected.get(&id) {
                        if decl.type_sha256.as_ref() != Some(address) || !found.insert(id) {
                            return Ok(false);
                        }
                    }
                }
            }
            if found.len() != expected.len() {
                return Ok(false);
            }
        }
        Ok(seen.len() == self.0.len())
    }
}
struct Report<'a>(&'a Addresses);
impl<'de> Visitor<'de> for Report<'_> {
    type Value = bool;
    fn expecting(&self, f: &mut fmt::Formatter) -> fmt::Result {
        f.write_str("v4 Inspector report")
    }
    fn visit_map<M: MapAccess<'de>>(self, mut fields: M) -> std::result::Result<bool, M::Error> {
        let (mut schema, mut seen) = (None, None);
        while let Some(key) = fields.next_key::<String>()? {
            match key.as_str() {
                "schema" if schema.is_none() => schema = Some(fields.next_value::<String>()?),
                "modules" if seen.is_none() => {
                    seen = Some(fields.next_value_seed(Modules(self.0))?)
                }
                "schema" | "modules" => return Err(de::Error::custom("duplicate report field")),
                _ => {
                    fields.next_value::<IgnoredAny>()?;
                }
            }
        }
        Ok(schema.as_deref() == Some("stratalint-raw-lean-report-v4") && seen == Some(true))
    }
}

pub fn measure(r: impl Read, expected: &Addresses) -> Result<(String, bool)> {
    // Prior to strict measurements, the report is an opaque, digest-bound artifact.
    if expected.is_empty() {
        return Ok((hash_file(r)?, true));
    }
    let mut stream = Hashed(r, Sha256::new());
    let mut de = serde_json::Deserializer::from_reader(BufReader::new(&mut stream));
    let evidence = (&mut de).deserialize_map(Report(expected))?;
    de.end()?;
    Ok((format!("sha256:{:x}", stream.1.finalize()), evidence))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn historical_bytes_without_pairs_only_need_hashing() {
        let data = b"opaque report from a prior release";
        assert_eq!(
            measure(&data[..], &Addresses::new()).unwrap(),
            (crate::hash(data), true)
        );
    }

    #[test]
    fn strict_address_beyond_two_gib() {
        // Feed JSON whitespace from a generator. No large temporary file or allocation.
        let start = br#"{"schema":"stratalint-raw-lean-report-v4","modules":["#;
        let end = br#"{"declarations":[{"kind":"theorem","name_key":"x","type_sha256":"address"}],"module":"A","source_path":"A.lean"}]}"#;
        let stream = (&start[..])
            .chain(io::repeat(b' ').take(1 << 31))
            .chain(&end[..]);
        let mut expected = Addresses::new();
        expected
            .entry("A.lean".into())
            .or_default()
            .insert(("x".into(), "theorem".into()), "address".into());
        assert!(measure(stream, &expected).unwrap().1);
    }
}
