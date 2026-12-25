use crate::policy::{self, Commit};
use rustix::{
    fd::OwnedFd,
    fs::{
        fstat, openat, renameat, renameat_with, statat, unlinkat, AtFlags, Mode, OFlags,
        RenameFlags, Stat,
    },
    io::Errno,
};
use std::{
    fs::{File, Permissions},
    hash::{BuildHasher, RandomState},
    io::{self, Write},
    os::unix::fs::{MetadataExt, PermissionsExt},
    path::Path,
};

const NAME: &str = "FILEMAP.md";

fn same_file(a: &Stat, b: &Stat) -> bool {
    a.st_dev == b.st_dev && a.st_ino == b.st_ino
}

struct Stage<'a> {
    dir: &'a OwnedFd,
    name: String,
    file: File,
}

impl<'a> Stage<'a> {
    fn new(dir: &'a OwnedFd, existing: bool) -> io::Result<Self> {
        // Exclusive creation is authoritative even if a name collides with an orphan.
        let suffix = RandomState::new().hash_one(std::process::id());
        let name = format!(".FILEMAP.md.{suffix:016x}.tmp");
        let mode = if existing { 0o600 } else { 0o666 };
        let flags = OFlags::WRONLY | OFlags::CREATE | OFlags::EXCL | OFlags::CLOEXEC;
        let file = File::from(openat(dir, &name, flags, Mode::from_raw_mode(mode))?);
        Ok(Self { dir, name, file })
    }

    fn owns_name(&self) -> io::Result<bool> {
        let named = statat(self.dir, &self.name, AtFlags::SYMLINK_NOFOLLOW)?;
        Ok(same_file(&named, &fstat(&self.file)?))
    }
}

impl Drop for Stage<'_> {
    fn drop(&mut self) {
        if self.owns_name().unwrap_or(false) {
            let _ = unlinkat(self.dir, &self.name, AtFlags::empty());
        }
    }
}

// With an extended POSIX ACL, the group bits encode a mask. Copying those
// bits alone can grant access to the owning group or an inherited named user.
#[cfg(target_os = "linux")]
fn preserve_acl(old: &File, new: &File) -> io::Result<()> {
    use rustix::fs::{fgetxattr, fgetxattr_query, fremovexattr, fsetxattr, XattrFlags};
    const ACL: &str = "system.posix_acl_access";
    match fgetxattr_query(old, ACL) {
        Ok(size) => {
            let mut acl = vec![0u8; size];
            let count = fgetxattr(old, ACL, acl.as_mut_slice())?;
            fsetxattr(new, ACL, &acl[..count], XattrFlags::empty())?;
        }
        Err(Errno::NODATA | Errno::NOTSUP) => match fgetxattr_query(new, ACL) {
            Ok(_) => fremovexattr(new, ACL)?,
            Err(Errno::NODATA | Errno::NOTSUP) => (),
            Err(e) => return Err(e.into()),
        },
        Err(e) => return Err(e.into()),
    }
    Ok(())
}

// The caller retains the shared read lock on the previous inode through commit.
// False means the destination changed. Do not retry a write against a new inode.
pub(super) fn publish(parent: &Path, prior: Option<&File>, bytes: &[u8]) -> io::Result<bool> {
    let dir = crate::directory(parent)?;
    let previous = if let Some(old) = prior {
        // Directory write access alone must not authorize replacing a read-only file.
        let flags = OFlags::WRONLY | OFlags::NOFOLLOW | OFlags::NONBLOCK | OFlags::CLOEXEC;
        let writer = File::from(openat(&dir, NAME, flags, Mode::empty())?);
        let before = fstat(old)?;
        if before.st_nlink == 0 || !same_file(&before, &fstat(&writer)?) {
            return Ok(false);
        }
        if before.st_nlink != 1 {
            return Err(io::Error::other(
                "cannot replace a multiply linked projection",
            ));
        }
        Some(before)
    } else {
        None
    };

    let mut stage = Stage::new(&dir, previous.is_some())?;
    crate::lock_regular(&stage.file, stage.file.metadata()?.is_file())?;
    if let Some(old) = &previous {
        let created = fstat(&stage.file)?;
        if old.st_uid != created.st_uid || old.st_gid != created.st_gid {
            return Err(io::Error::other("cannot preserve projection ownership"));
        }
    }
    stage.file.write_all(bytes)?;
    if let Some(old) = prior {
        #[cfg(target_os = "linux")]
        preserve_acl(old, &stage.file)?;
        let mode = old.metadata()?.mode() & 0o777;
        stage.file.set_permissions(Permissions::from_mode(mode))?;
    }
    stage.file.sync_all()?;
    let staged = stage.file.metadata()?;
    if !stage.owns_name()? {
        return Err(io::Error::other("staging file changed during publication"));
    }
    let (unchanged, links) = if let Some(old) = &previous {
        let now = statat(&dir, NAME, AtFlags::SYMLINK_NOFOLLOW)?;
        (
            same_file(old, &now)
                && old.st_mode == now.st_mode
                && old.st_uid == now.st_uid
                && old.st_gid == now.st_gid,
            now.st_nlink as u64,
        )
    } else {
        (false, 0)
    };
    match policy::commit(
        staged.len(),
        bytes.len() as u64,
        staged.nlink(),
        prior.is_some(),
        unchanged,
        links,
    ) {
        Commit::Refuse if !unchanged && prior.is_some() => return Ok(false),
        Commit::Refuse => return Err(io::Error::other("unsafe or incomplete FILEMAP publication")),
        Commit::Create => {
            match renameat_with(&dir, &stage.name, &dir, NAME, RenameFlags::NOREPLACE) {
                Err(Errno::EXIST) => return Ok(false),
                result => result?,
            }
        }
        Commit::Replace => renameat(&dir, &stage.name, &dir, NAME)?,
    }
    Ok(true)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    #[test]
    fn dropping_an_incomplete_stage_only_removes_its_own_name() {
        let root = std::env::temp_dir().join(format!("filemap-stage-{}", std::process::id()));
        fs::create_dir(&root).unwrap();
        let dir = crate::directory(&root).unwrap();
        let output = root.join(NAME);
        fs::write(&output, b"old").unwrap();
        // A delayed first writer must not replace an entry that appeared meanwhile.
        assert!(!publish(&root, None, b"new").unwrap());
        assert_eq!(fs::read_dir(&root).unwrap().count(), 1);
        let mut partial = Stage::new(&dir, true).unwrap();
        partial.file.write_all(b"partial").unwrap();
        let name = root.join(&partial.name);
        drop(partial);
        assert!(!name.exists());
        let replaced = Stage::new(&dir, true).unwrap();
        let name = root.join(&replaced.name);
        fs::remove_file(&name).unwrap();
        fs::write(&name, b"other writer").unwrap();
        drop(replaced);
        assert_eq!(fs::read(&name).unwrap(), b"other writer");
        assert_eq!(fs::read(&output).unwrap(), b"old");
        fs::remove_dir_all(&root).unwrap();
    }
}
