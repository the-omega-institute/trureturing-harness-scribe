#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[path = "../bytes.rs"]
mod bytes;
mod policy;

#[cfg(not(verus_keep_ghost))]
mod manifest;
#[cfg(not(verus_keep_ghost))]
mod projection;

#[cfg(not(verus_keep_ghost))]
fn directory(path: &std::path::Path) -> rustix::io::Result<rustix::fd::OwnedFd> {
    use rustix::fs::{Mode, OFlags};
    // Only look up named files. Reading the directory would require permission to list it.
    #[cfg(target_os = "linux")]
    let access = OFlags::PATH;
    #[cfg(target_os = "macos")]
    let access = OFlags::from_bits_retain(libc::O_SEARCH as _);
    #[cfg(not(any(target_os = "linux", target_os = "macos")))]
    let access = OFlags::RDONLY;
    rustix::fs::open(
        path,
        OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC | access,
        Mode::empty(),
    )
}

// The lock belongs to this open file description and is released on close.
#[cfg(not(verus_keep_ghost))]
fn lock_regular(file: &std::fs::File, regular: bool) -> std::io::Result<()> {
    use std::io::{Error, ErrorKind};
    let lock = regular.then(|| file.try_lock_shared());
    if policy::accessible(regular, matches!(lock, Some(Ok(())))) {
        return Ok(());
    }
    Err(match lock {
        Some(Err(e)) => e.into(),
        _ => Error::new(ErrorKind::InvalidInput, "expected a regular file"),
    })
}

#[cfg(not(verus_keep_ghost))]
fn main() -> std::process::ExitCode {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let check = match args.as_slice() {
        [] => false,
        [arg] if arg == "--check" => true,
        _ => {
            eprintln!(concat!(
                "usage: dotnet run --project tools/StrataLint.Scribe -- ",
                "filemap [--check] | lean-inputs [--affected] --paths-from <file|-> [--base <revision>] | emit --paths-from <file|-> [--scoped] [--check] ",
                "| content-check --scoped [--report <file>] --targets-from <file> --paths-from <file> ",
                "| resources pack --out <file> | resources verify --pack <file> ",
                "| resources release --out <directory> ",
                "| resources verify-release --dir <directory> [--total-sha256 <digest>] ",
                "| scripts verify [--paths-from <file|->]"
            ));
            return 2.into();
        }
    };
    let cwd = match std::env::current_dir() {
        Ok(cwd) => cwd,
        Err(error) => {
            eprintln!("{error}");
            return 2.into();
        }
    };
    let Some(root) = cwd
        .ancestors()
        .find(|p| p.join("global.json").is_file() && p.join("Blueprint").is_dir())
    else {
        eprintln!("Could not locate a repository root containing global.json and Blueprint/.");
        return 2.into();
    };
    match projection::run(root, check) {
        Ok(policy::Action::Current) => println!("checked: {}", projection::OUTPUT),
        Ok(policy::Action::Write) => println!("wrote: {}", projection::OUTPUT),
        Ok(policy::Action::Stale) => {
            eprintln!("out of date: {}", projection::OUTPUT);
            return 1.into();
        }
        Ok(policy::Action::Unstable) => {
            eprintln!("filemap emit failed: FILEMAP projection writer is not byte deterministic.");
            return 2.into();
        }
        Err(message) => {
            eprintln!("filemap emit failed: {message}");
            return 2.into();
        }
    }
    0.into()
}

#[cfg(test)]
mod tests;
