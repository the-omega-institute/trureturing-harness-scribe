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
    os::unix::fs::{FileExt, MetadataExt, PermissionsExt},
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
        let flags = OFlags::RDWR | OFlags::CREATE | OFlags::EXCL | OFlags::CLOEXEC;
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

#[cfg(target_os = "linux")]
const ACL: &str = "system.posix_acl_access";

#[cfg(target_os = "linux")]
fn read_acl(file: &File) -> io::Result<Option<Vec<u8>>> {
    use rustix::fs::{fgetxattr, fgetxattr_query};
    match fgetxattr_query(file, ACL) {
        Ok(size) => {
            let mut acl = vec![0u8; size];
            let count = fgetxattr(file, ACL, acl.as_mut_slice())?;
            acl.truncate(count);
            Ok(Some(acl))
        }
        Err(Errno::NODATA | Errno::NOTSUP) => Ok(None),
        Err(e) => Err(e.into()),
    }
}

// On Linux the group bits can be an ACL mask. Preserve the actual access
// entries, including their absence, independently of ordinary mode bits.
#[derive(PartialEq)]
struct Access {
    uid: u32,
    gid: u32,
    mode: u32,
    #[cfg(target_os = "linux")]
    acl: Option<Vec<u8>>,
}

impl Access {
    fn get(file: &File) -> io::Result<Self> {
        let meta = file.metadata()?;
        Ok(Self {
            uid: meta.uid(),
            gid: meta.gid(),
            mode: meta.mode() & 0o777,
            #[cfg(target_os = "linux")]
            acl: read_acl(file)?,
        })
    }

    fn apply(&self, file: &File) -> io::Result<()> {
        let created = file.metadata()?;
        if self.uid != created.uid() || self.gid != created.gid() {
            return Err(io::Error::other("cannot preserve projection ownership"));
        }
        #[cfg(target_os = "linux")]
        {
            use rustix::fs::{fremovexattr, fsetxattr, XattrFlags};
            if let Some(acl) = &self.acl {
                fsetxattr(file, ACL, acl, XattrFlags::empty())?;
            } else if read_acl(file)?.is_some() {
                fremovexattr(file, ACL)?;
            }
        }
        file.set_permissions(Permissions::from_mode(self.mode))
    }
}

// Same-size edits can be invisible to coarse filesystem timestamps.
fn contents_match(file: &File, bytes: &[u8]) -> io::Result<bool> {
    let mut buf = [0u8; 8192];
    let mut offset = 0;
    for chunk in bytes.chunks(buf.len()) {
        file.read_exact_at(&mut buf[..chunk.len()], offset)?;
        if !crate::bytes::same(chunk, &buf[..chunk.len()]) {
            return Ok(false);
        }
        offset += chunk.len() as u64;
    }
    Ok(file.metadata()?.len() == offset)
}

fn still_bound(parent: &Path, dir: &OwnedFd) -> io::Result<bool> {
    let live = crate::directory(parent)?;
    Ok(same_file(&fstat(dir)?, &fstat(live)?))
}

struct Previous<'a> {
    file: &'a File,
    bytes: &'a [u8],
    stat: Stat,
    access: Access,
}

impl Previous<'_> {
    fn same_metadata(&self, now: &Stat) -> bool {
        let old = &self.stat;
        old.st_mode == now.st_mode
            && old.st_uid == now.st_uid
            && old.st_gid == now.st_gid
            && old.st_size == now.st_size
            && old.st_mtime == now.st_mtime
            && old.st_mtime_nsec == now.st_mtime_nsec
            && old.st_ctime == now.st_ctime
            && old.st_ctime_nsec == now.st_ctime_nsec
    }
}

// The caller retains the shared read lock on the previous inode through commit.
// False means the destination changed. Do not retry a write against a new inode.
pub(super) fn publish(
    parent: &Path,
    prior: Option<(&File, &[u8])>,
    bytes: &[u8],
) -> io::Result<bool> {
    let dir = crate::directory(parent)?;
    let previous = if let Some((old, current)) = prior {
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
        Some(Previous {
            file: old,
            bytes: current,
            stat: before,
            access: Access::get(old)?,
        })
    } else {
        None
    };

    let mut stage = Stage::new(&dir, previous.is_some())?;
    crate::lock_regular(&stage.file, stage.file.metadata()?.is_file())?;
    stage.file.write_all(bytes)?;
    if let Some(old) = &previous {
        old.access.apply(&stage.file)?;
    }
    let prepared = Access::get(&stage.file)?;
    stage.file.sync_all()?;
    commit(parent, &stage, &prepared, previous.as_ref(), bytes)
}

fn commit(
    parent: &Path,
    stage: &Stage<'_>,
    prepared: &Access,
    prior: Option<&Previous<'_>>,
    bytes: &[u8],
) -> io::Result<bool> {
    let dir = stage.dir;
    // Finish bulk reads before the final access and path comparisons.
    let stage_matches = contents_match(&stage.file, bytes)?;
    let (unchanged, access_matches, links) = if let Some(old) = prior {
        let same_bytes = contents_match(old.file, old.bytes)?;
        let access_matches = *prepared == old.access && Access::get(old.file)? == old.access;
        let now = statat(dir, NAME, AtFlags::SYMLINK_NOFOLLOW)?;
        if !same_file(&old.stat, &now) {
            return Ok(false);
        }
        (
            same_bytes && old.same_metadata(&now),
            access_matches,
            now.st_nlink as u64,
        )
    } else {
        (false, false, 0)
    };
    let staged = stage.file.metadata()?;
    let valid_stage =
        stage_matches && Access::get(&stage.file)? == *prepared && stage.owns_name()?;
    // A directory handle survives rename. Resolve the live name again without
    // following links before either kind of publication.
    if !policy::publication_intact(
        still_bound(parent, dir)?,
        valid_stage,
        prior.is_some(),
        unchanged,
        access_matches,
    ) {
        return Err(io::Error::other(
            "FILEMAP destination or staging file changed during publication",
        ));
    }
    match policy::commit(
        staged.len(),
        bytes.len() as u64,
        staged.nlink(),
        prior.is_some(),
        unchanged,
        links,
    ) {
        Commit::Refuse => return Err(io::Error::other("unsafe or incomplete FILEMAP publication")),
        Commit::Create => {
            match renameat_with(dir, &stage.name, dir, NAME, RenameFlags::NOREPLACE) {
                Err(Errno::EXIST) => return Ok(false),
                result => result?,
            }
        }
        Commit::Replace => renameat(dir, &stage.name, dir, NAME)?,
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

    #[test]
    fn changing_the_live_directory_refuses_creation_and_replacement() {
        let root = std::env::temp_dir().join(format!("filemap-parent-{}", std::process::id()));
        fs::create_dir(&root).unwrap();
        let parent = root.join("Generated");
        for replace in [false, true] {
            fs::create_dir(&parent).unwrap();
            let dir = crate::directory(&parent).unwrap();
            let path = parent.join(NAME);
            let old = replace.then(|| {
                fs::write(&path, b"old").unwrap();
                File::open(&path).unwrap()
            });
            let prior = old.as_ref().map(|file| Previous {
                file,
                bytes: b"old",
                stat: fstat(file).unwrap(),
                access: Access::get(file).unwrap(),
            });
            let mut stage = Stage::new(&dir, replace).unwrap();
            stage.file.write_all(b"new").unwrap();
            if let Some(old) = &prior {
                old.access.apply(&stage.file).unwrap();
            }
            let prepared = Access::get(&stage.file).unwrap();
            stage.file.sync_all().unwrap();
            let moved = root.join(format!("moved-{replace}"));
            fs::rename(&parent, &moved).unwrap();
            fs::create_dir(&parent).unwrap();
            assert!(commit(&parent, &stage, &prepared, prior.as_ref(), b"new").is_err());
            drop(stage);
            assert!(!path.exists());
            if replace {
                assert_eq!(fs::read(moved.join(NAME)).unwrap(), b"old");
            }
            assert_eq!(fs::read_dir(moved).unwrap().count(), usize::from(replace));
            fs::remove_dir(&parent).unwrap();
        }
        fs::remove_dir_all(root).unwrap();
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn identical_mode_does_not_authorize_restoring_a_revoked_acl_entry() {
        use rustix::fs::{fsetxattr, XattrFlags};
        let parent = std::env::temp_dir().join(format!("filemap-acl-{}", std::process::id()));
        fs::create_dir(&parent).unwrap();
        let dir = crate::directory(&parent).unwrap();
        let path = parent.join(NAME);
        fs::write(&path, b"old").unwrap();
        let file = File::open(&path).unwrap();
        // Linux POSIX ACL v2. The mask remains readable while the named
        // user's entry changes. The owning group has no access.
        let acl = |named: u16| {
            let mut bytes = 2u32.to_le_bytes().to_vec();
            for (tag, rights, id) in [
                (1u16, 6, u32::MAX),
                (2, named, 65534),
                (4, 0, u32::MAX),
                (16, 4, u32::MAX),
                (32, 0, u32::MAX),
            ] {
                bytes.extend(tag.to_le_bytes());
                bytes.extend(rights.to_le_bytes());
                bytes.extend(id.to_le_bytes());
            }
            bytes
        };
        let set = |rights| fsetxattr(&file, ACL, &acl(rights), XattrFlags::empty());
        let initial = set(4);
        if initial == Err(Errno::NOTSUP) {
            fs::remove_dir_all(parent).unwrap();
            return;
        }
        initial.unwrap();
        let old = Previous {
            file: &file,
            bytes: b"old",
            stat: fstat(&file).unwrap(),
            access: Access::get(&file).unwrap(),
        };
        let mut stage = Stage::new(&dir, true).unwrap();
        stage.file.write_all(b"new").unwrap();
        old.access.apply(&stage.file).unwrap();
        let prepared = Access::get(&stage.file).unwrap();
        assert!(prepared == old.access);
        stage.file.sync_all().unwrap();
        set(0).unwrap();
        let revoked = Access::get(&file).unwrap();
        assert_eq!(revoked.mode, prepared.mode);
        assert_ne!(revoked.acl, prepared.acl);
        assert!(commit(&parent, &stage, &prepared, Some(&old), b"new").is_err());
        drop(stage);
        assert_eq!(fs::read(&path).unwrap(), b"old");
        assert_eq!(read_acl(&File::open(&path).unwrap()).unwrap(), Some(acl(0)));
        assert_eq!(fs::read_dir(&parent).unwrap().count(), 1);
        fs::remove_dir_all(parent).unwrap();
    }
}
