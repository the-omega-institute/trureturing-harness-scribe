use crate::frozen_bindings::{compare, Binding};
use crate::Result;
use serde::Deserialize;
use std::io::Read;

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Declaration {
    name: String,
    kind: String,
    official_type: Option<String>,
}

impl Declaration {
    fn binding(&self) -> Binding<'_> {
        Binding {
            name: self.name.as_bytes(),
            kind: self.kind.as_bytes(),
            official_type: self.official_type.as_ref().map(|s| s.as_bytes()),
        }
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Module {
    path: String,
    stored_statement: String,
    compiled_statement: String,
    stored: Vec<Declaration>,
    compiled: Vec<Declaration>,
}

pub fn verify(input: impl Read) -> Result<()> {
    let modules: Vec<Module> = serde_json::from_reader(input)?;
    for module in modules {
        let stored: Vec<_> = module.stored.iter().map(Declaration::binding).collect();
        let compiled: Vec<_> = module.compiled.iter().map(Declaration::binding).collect();
        if !compare(
            module.stored_statement.as_bytes(),
            module.compiled_statement.as_bytes(),
            &stored,
            &compiled,
        ) {
            return Err(format!("frozen compiled statement mismatch: {}", module.path).into());
        }
    }
    Ok(())
}
