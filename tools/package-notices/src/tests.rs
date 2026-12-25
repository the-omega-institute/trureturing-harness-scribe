use super::*;
use std::os::unix::fs::symlink;

#[test]
fn pins_reject_resolved_or_restored_drift_independently() {
    assert!(decision::lock_matches(b"1", b"1", b"hash", b"hash"));
    assert!(!decision::lock_matches(b"1", b"2", b"hash", b"hash"));
    assert!(!decision::lock_matches(b"1", b"1", b"hash", b"hash!"));
    assert!(!decision::same(b"expected", b"observed"));
}

#[test]
fn selects_exact_nuget_paths() {
    assert!(decision::extras(b"ThirdPartyNotices.rtf").qualified);
    assert!(decision::extras(b"ThirdPartyNotices.txt").notice);
    assert!(!decision::extras(b"ThirdPartyNotices.txt.bak").notice);
    assert!(decision::extras(b"ExternalDependencyLicenses//qpdf.txt").notice);
    assert!(!decision::extras(b"ExternalDependencyLicensesExtra/a").notice);
    assert!(decision::extras(b"LatoFont/OFL.txt").font);
    assert!(!decision::extras(b"LatoFont.txt").font);
    assert!(decision::analyzer(
        b"Microsoft.CodeAnalysis.BannedApiAnalyzers"
    ));
    assert!(!decision::analyzer(b"Microsoft.CodeAnalysis.Common"));
}

#[test]
fn partial_stage_rejects_links_and_can_be_repeated() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let root = temp.path();
    let mut inventory = Inventory::default();
    inventory.notice("one", b"one".to_vec())?;
    inventory.notice("two/data", b"two".to_vec())?;
    let dir = root.join(NOTICES);
    fs::create_dir(&dir)?;
    let outside = tempfile::tempdir()?;
    let target = outside.path().join("data");
    fs::write(&target, b"protected")?;
    symlink(outside.path(), dir.join("two"))?;
    assert!(inventory.stage(root).is_err());
    assert_eq!(fs::read(dir.join("one"))?, b"one");
    fs::remove_file(dir.join("two"))?;
    fs::create_dir(dir.join("two"))?;
    symlink(&target, dir.join("two/data"))?;
    assert!(inventory.stage(root).is_err());
    assert_eq!(fs::read(&target)?, b"protected");
    fs::remove_file(dir.join("two/data"))?;
    inventory.stage(root)?;
    inventory.stage(root)?;
    assert_eq!(fs::read(dir.join("two/data"))?, b"two");
    Ok(())
}

#[test]
fn reports_first_expected_error_before_extra_files() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let root = temp.path();
    let mut inventory = Inventory::default();
    inventory.notice("one", b"one".to_vec())?;
    inventory.notice("two", b"two".to_vec())?;
    inventory.stage(root)?;
    fs::write(root.join(NOTICES).join("one"), b"x")?;
    fs::remove_file(root.join(NOTICES).join("two"))?;
    fs::write(root.join(NOTICES).join("extra"), b"x")?;
    assert_eq!(
        inventory
            .verify(root, &Value::Null)
            .unwrap_err()
            .to_string(),
        "Content mismatch: THIRD-PARTY-NOTICES/one"
    );
    assert!(inventory.notice("one", b"duplicate".to_vec()).is_err());
    assert!(inventory.notice("../escape", vec![1]).is_err());
    assert!(inventory.notice("empty", vec![]).is_err());
    Ok(())
}

#[test]
fn library_errors_precede_target_errors() {
    use decision::{graph, Graph};
    assert_eq!(graph(b"a", b"b", b"wrong", b"1", b"2"), Graph::Libraries);
    assert_eq!(graph(b"a", b"a", b"wrong", b"1", b"1"), Graph::Target);
    let framework = graph::FRAMEWORK.as_bytes();
    assert_eq!(graph(b"a", b"a", framework, b"1", b"2"), Graph::Target);
    assert_eq!(graph(b"a", b"a", framework, b"1", b"1"), Graph::Accepted);
}

#[test]
fn later_permission_failure_cannot_mask_an_earlier_file_error() -> Result<()> {
    use std::os::unix::fs::PermissionsExt;
    let temp = tempfile::tempdir()?;
    let root = temp.path();
    let mut inventory = Inventory::default();
    inventory.notice("first", b"first".to_vec())?;
    inventory.notice("second", b"second".to_vec())?;
    inventory.stage(root)?;
    let first = root.join(NOTICES).join("first");
    fs::set_permissions(
        root.join(NOTICES).join("second"),
        fs::Permissions::from_mode(0o000),
    )?;
    fs::remove_file(&first)?;
    for reason in ["Missing regular file", "Content mismatch"] {
        assert_eq!(
            inventory
                .verify(root, &Value::Null)
                .unwrap_err()
                .to_string(),
            format!("{reason}: {NOTICES}/first")
        );
        fs::write(&first, b"changed")?;
    }
    Ok(())
}

#[test]
fn parent_extras_precede_descendants() -> Result<()> {
    let temp = tempfile::tempdir()?;
    fs::create_dir_all(temp.path().join(LIB))?;
    fs::write(temp.path().join(LIB).join("aa.tmp"), b"")?;
    fs::write(temp.path().join("lib/zz.tmp"), b"")?;
    assert_eq!(
        reject_extras(temp.path(), "lib", &[])
            .unwrap_err()
            .to_string(),
        "Unaccounted file: lib/zz.tmp"
    );
    Ok(())
}
