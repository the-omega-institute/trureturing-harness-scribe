#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

#[path = "../../../verification/bytes.rs"]
mod bytes;
pub(crate) use bytes::same;

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (version@ == resolved@ && locked@ == restored@),
))]
pub fn lock_matches(version: &[u8], resolved: &[u8], locked: &[u8], restored: &[u8]) -> bool {
    same(version, resolved) && same(locked, restored)
}

// Select the runtime rows before resolving any project or package edges.
#[cfg_attr(test, derive(Debug, PartialEq, Eq))]
pub enum Kind {
    BuildOnly,
    Package,
    Project,
    Invalid,
}

#[cfg_attr(verus_keep_ghost, verus_spec(k => ensures
    (k == Kind::BuildOnly) == !runtime,
    (k == Kind::Package) == (runtime && kind@ == "package".spec_bytes()),
    (k == Kind::Project) == (runtime && kind@ != "package".spec_bytes() && kind@ == "project".spec_bytes()),
    (k == Kind::Invalid) == (runtime && kind@ != "project".spec_bytes() && kind@ != "package".spec_bytes()),
))]
pub fn select(runtime: bool, kind: &[u8]) -> Kind {
    if !runtime {
        Kind::BuildOnly
    } else if same(kind, "package".as_bytes()) {
        Kind::Package
    } else if same(kind, "project".as_bytes()) {
        Kind::Project
    } else {
        Kind::Invalid
    }
}

// The returned index selects the resolved version, or the length for a
// build-only reference. File inventories use the same exact membership test.
#[cfg_attr(verus_keep_ghost, verus_spec(i => ensures
    i <= keys.len(),
    forall|j:int| 0 <= j < i ==> #[trigger] keys@[j]@ != key@,
    i < keys.len() ==> keys@[i as int]@ == key@,
))]
pub fn lookup(keys: &[&[u8]], key: &[u8]) -> usize {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= keys.len(), forall|j:int| 0 <= j < i ==> #[trigger] keys@[j]@ != key@,
        decreases keys.len() - i,
    ))]
    while i < keys.len() {
        if same(keys[i], key) {
            return i;
        }
        i += 1;
    }
    i
}

#[cfg_attr(test, derive(Debug, PartialEq, Eq))]
pub enum Graph {
    Libraries,
    Target,
    Accepted,
}

// Compare canonical JSON encodings. The library diagnostic takes priority
// even if the runtime target and its entire graph have also been replaced.
#[cfg_attr(verus_keep_ghost, verus_spec(g => ensures
    (g == Graph::Libraries) == (libs@ != shipped@),
    (g == Graph::Target) == (libs@ == shipped@ &&
        (name@ != ".NETCoreApp,Version=v10.0".spec_bytes() || expected@ != active@)),
    (g == Graph::Accepted) == (libs@ == shipped@ &&
        name@ == ".NETCoreApp,Version=v10.0".spec_bytes() && expected@ == active@),
))]
pub fn graph(libs: &[u8], shipped: &[u8], name: &[u8], expected: &[u8], active: &[u8]) -> Graph {
    if !same(libs, shipped) {
        Graph::Libraries
    } else if !same(name, ".NETCoreApp,Version=v10.0".as_bytes()) || !same(expected, active) {
        Graph::Target
    } else {
        Graph::Accepted
    }
}

pub struct FileRow<'a> {
    pub regular: bool,
    pub pin: Option<&'a [u8]>,
    pub observed: &'a [u8],
}

#[cfg(verus_keep_ghost)]
verus! {
    pub open spec fn valid(row: FileRow) -> bool {
        row.regular && match row.pin {
            Some(pin) => pin@ == row.observed@,
            None => true,
        }
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(i => ensures
    i <= rows.len(),
    forall|j:int| 0 <= j < i ==> #[trigger] valid(rows@[j]),
    i < rows.len() ==> !valid(rows@[i as int]),
))]
pub fn first_error(rows: &[FileRow]) -> usize {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= rows.len(), forall|j:int| 0 <= j < i ==> #[trigger] valid(rows@[j]),
        decreases rows.len() - i,
    ))]
    while i < rows.len() {
        let row = &rows[i];
        if !row.regular {
            return i;
        }
        if let Some(pin) = row.pin {
            if !same(pin, row.observed) {
                return i;
            }
        }
        i += 1;
    }
    i
}

#[cfg(verus_keep_ghost)]
verus! {
    pub open spec fn prefix(path: Seq<u8>, head: Seq<u8>) -> bool {
        head.len() <= path.len() && forall|i: int| 0 <= i < head.len() ==> path[i] == head[i]
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures ok == prefix(path@,head@)))]
fn starts(path: &[u8], head: &[u8]) -> bool {
    if path.len() < head.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= head.len(), head.len() <= path.len(),
            forall|j:int| 0 <= j < i ==> path@[j] == head@[j],
        decreases head.len() - i,
    ))]
    while i < head.len() {
        if path[i] != head[i] {
            return false;
        }
        i += 1;
    }
    true
}

// NuGet entries outside the SDK asset tables that ship in the package.
pub struct Extras {
    pub font: bool,
    pub notice: bool,
    pub qualified: bool,
}

#[cfg_attr(verus_keep_ghost, verus_spec(e => ensures
    e.font == prefix(path@, "LatoFont/".spec_bytes()),
    e.qualified == (path@ == "ThirdPartyNotices.rtf".spec_bytes() ||
                     path@ == "ThirdPartyNotices.txt".spec_bytes()),
    e.notice == (e.qualified || path@ == "LICENSE.md".spec_bytes() ||
                 prefix(path@, "ExternalDependencyLicenses/".spec_bytes())),
))]
pub fn extras(path: &[u8]) -> Extras {
    let qualified = same(path, "ThirdPartyNotices.rtf".as_bytes())
        || same(path, "ThirdPartyNotices.txt".as_bytes());
    Extras {
        font: starts(path, "LatoFont/".as_bytes()),
        qualified,
        notice: qualified
            || same(path, "LICENSE.md".as_bytes())
            || starts(path, "ExternalDependencyLicenses/".as_bytes()),
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(is_analyzer => ensures
    is_analyzer == (id@ == "Microsoft.CodeAnalysis.BannedApiAnalyzers".spec_bytes()),
))]
pub fn analyzer(id: &[u8]) -> bool {
    same(id, "Microsoft.CodeAnalysis.BannedApiAnalyzers".as_bytes())
}
