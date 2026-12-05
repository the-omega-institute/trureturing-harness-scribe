use std::env;
use std::fs;
use std::io;
use std::process::{Command, ExitCode};

fn main() -> io::Result<ExitCode> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    let output = args.get(5).filter(|_| args.len() == 6).ok_or_else(|| {
        io::Error::new(
            io::ErrorKind::InvalidInput,
            "expected the Truth exporter arguments",
        )
    })?;
    let executable = env::var_os("TRUTH_UNMODIFIED_EXPORTER")
        .ok_or_else(|| io::Error::new(io::ErrorKind::NotFound, "TRUTH_UNMODIFIED_EXPORTER"))?;
    if !Command::new(executable).args(&args).status()?.success() {
        return Ok(ExitCode::FAILURE);
    }
    let original = fs::read_to_string(output)?;
    let before = r#""node_axiom_closure": ["Classical.choice", "Quot.sound", "propext"]"#;
    let after = r#""node_axiom_closure": ["Classical.choice", "Quot.sound", "test.changed"]"#;
    if !original.contains(before) {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "expected the fixture's node axioms",
        ));
    }
    fs::write(output, original.replacen(before, after, 1))?;
    Ok(ExitCode::SUCCESS)
}
