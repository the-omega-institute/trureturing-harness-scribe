//! Select the batch-local axiom owner and call the installed proof rules in order.

#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

#[cfg(verus_keep_ghost)]
verus! {
    spec fn debt(path: Seq<u16>) -> bool {
        let expected = "D5/X_Assumptions/AxiomDebt.lean".spec_bytes();
        path.len() == expected.len() &&
            forall|i:int| 0 <= i < path.len() ==> #[trigger] path[i] == expected[i] as u16
    }
}
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures result == debt(s@)))]
fn is_owner(s: &[u16]) -> bool {
    let expected = "D5/X_Assumptions/AxiomDebt.lean".as_bytes();
    if s.len() != expected.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= s.len(), s.len() == expected.len(),
            expected@ == "D5/X_Assumptions/AxiomDebt.lean".spec_bytes(),
            forall|j:int| 0 <= j < i ==> #[trigger] s@[j] == expected@[j] as u16,
        decreases s.len() - i,
    ))]
    while i < s.len() {
        if s[i] != expected[i] as u16 {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg(verus_keep_ghost)]
verus! {
    type Paths = Seq<Option<Seq<u16>>>;

    // Index -1 means no row in the prefix is the debt owner.
    spec fn selected(paths: Paths, owner: int) -> bool {
        -1 <= owner < paths.len() &&
            forall|i: int| 0 <= i < paths.len() ==> match #[trigger] paths[i] {
                None => false,
                Some(p) => p.len() > 0 && (debt(p) == (owner == i)),
            }
    }

    spec fn invalid(paths: Paths) -> bool {
        let last = paths.len() - 1;
        match paths[last] {
            None => true,
            Some(s) => s.len() == 0 || (debt(s) && exists|j: int|
                0 <= j < last && match #[trigger] paths[j] {
                    None => false, Some(before) => debt(before),
                }),
        }
    }

    // Observations of the foreign calls, without assumptions about their replies.
    trait Trace {
        spec fn paths(&self) -> Paths;
        spec fn results(&self) -> Seq<i32>;
    }
}
#[cfg(not(verus_keep_ghost))]
trait Trace {}

// Only the provider can report findings. Its status describes transport success.
trait Batch: Trace {
    #[cfg_attr(verus_keep_ghost, verus_spec(p =>
        requires i == old(self).paths().len(), old(self).results().len() == 0,
            exists|k: int| selected(old(self).paths(), k),
        ensures self.paths() == old(self).paths().push(match p {
            Some(s) => Some(s@), None => None,
        }), self.results() == old(self).results(),
    ))]
    fn path(&mut self, i: i32) -> Option<&[u16]>;

    #[cfg_attr(verus_keep_ghost, verus_spec(code =>
        requires count > 0, count == old(self).paths().len(),
            selected(old(self).paths(), owner as int),
            scoped == 1, registered == (if owner >= 0 { 1int } else { 0int }),
            (rule == 2 && old(self).results().len() == 0)
            || (rule == 20 && old(self).results().len() == 1 && old(self).results()[0] == 0),
        ensures self.paths() == old(self).paths(),
            self.results() == old(self).results().push(code),
    ))]
    fn judge(&mut self, rule: i32, count: i32, owner: i32, scoped: i32, registered: i32) -> i32;
}

#[cfg_attr(verus_keep_ghost, verus_spec(code =>
    requires old(b).paths().len() == 0, old(b).results().len() == 0,
    ensures
        code == if b.results().len() == 2 && b.results()[0] == 0 && b.results()[1] == 0 { 0i32 } else { -1i32 },
        count <= 0 || !read || !emit || !judge ==>
            b.paths().len() == 0 && b.results().len() == 0,
        count > 0 && read && emit && judge ==>
            0 < b.paths().len() <= count &&
            (if b.results().len() == 0 {
                invalid(b.paths())
            } else {
                b.paths().len() == count && (exists|k: int| selected(b.paths(), k)) &&
                b.results().len() == (if b.results()[0] == 0 { 2int } else { 1int })
            }),
))]
fn run<B: Batch>(b: &mut B, count: i32, read: bool, emit: bool, judge: bool) -> i32 {
    if count <= 0 || !read || !emit || !judge {
        return -1;
    }
    let mut owner = -1;
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant 0 <= i <= count, count > 0, read, emit, judge,
            i == b.paths().len(), selected(b.paths(), owner as int),
            b.results().len() == 0,
        decreases count - i,
    ))]
    while i < count {
        let Some(path) = b.path(i) else {
            return -1;
        };
        if path.is_empty() {
            return -1;
        }
        if is_owner(path) {
            if owner >= 0 {
                #[cfg(verus_keep_ghost)]
                proof! { assert(debt(b.paths()[owner as int].unwrap())); }
                return -1;
            }
            owner = i;
        }
        i += 1;
    }
    let registered = if owner >= 0 { 1 } else { 0 };
    if b.judge(2, count, owner, 1, registered) != 0 {
        return -1;
    }
    if b.judge(20, count, owner, 1, registered) != 0 {
        return -1;
    }
    0
}

// The callback reports UTF-16 code units. Reject malformed spans before borrowing.
#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (n > 0 && address > 0 && address % 2 == 0 &&
        2 * n as int <= isize::MAX && address as int + 2 * n as int <= usize::MAX),
))]
fn readable(address: usize, n: i32) -> bool {
    n > 0
        && address != 0
        && address % 2 == 0
        && n as usize <= isize::MAX as usize / 2
        && address <= usize::MAX - 2 * n as usize
}

#[cfg(not(verus_keep_ghost))]
mod abi {
    use super::{readable, run, Batch, Trace};

    pub(super) type Read = extern "C" fn(i32, i32, i32, i32, *mut *const u16) -> i32;
    pub(super) type Emit = extern "C" fn(i32, *const u16, i32) -> i32;
    type Judge = unsafe extern "C" fn(i32, i32, i32, i32, i32, Option<Read>, Option<Emit>) -> i32;

    struct Callbacks {
        read: Option<Read>,
        emit: Option<Emit>,
        judge: Option<Judge>,
    }

    impl Trace for Callbacks {}

    impl Batch for Callbacks {
        fn path(&mut self, i: i32) -> Option<&[u16]> {
            const PATH: i32 = 0;
            let mut data = std::ptr::null();
            let len = (self.read?)(PATH, i, 0, 0, &mut data);
            if !readable(data.addr(), len) {
                return None;
            }
            // SAFETY: the exclusive borrow ends before another callback can unpin data.
            Some(unsafe { std::slice::from_raw_parts(data, len as usize) })
        }

        fn judge(
            &mut self,
            rule: i32,
            count: i32,
            owner: i32,
            scoped: i32,
            registered: i32,
        ) -> i32 {
            let Some(judge) = self.judge else {
                return -1;
            };
            // SAFETY: the caller keeps the provider and both callbacks live for the call.
            unsafe { judge(rule, count, owner, scoped, registered, self.read, self.emit) }
        }
    }

    /// # Safety
    /// Non-null callbacks must implement the installed trureturing_proof_findings_v1
    /// ABI and must not unwind. Read pins each returned UTF-16 span in one allocation
    /// until the next read. Emit consumes its message synchronously. All three
    /// function pointers must remain valid until this function returns.
    #[no_mangle]
    pub unsafe extern "C" fn scoped_report_proof_v1(
        count: i32,
        read: Option<Read>,
        emit: Option<Emit>,
        judge: Option<Judge>,
    ) -> i32 {
        let mut b = Callbacks { read, emit, judge };
        run(
            &mut b,
            count,
            read.is_some(),
            emit.is_some(),
            judge.is_some(),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::{
        abi::{scoped_report_proof_v1, Emit, Read},
        is_owner, readable, run, Batch, Trace,
    };

    #[derive(Default)]
    struct Probe {
        paths: Vec<Vec<u16>>,
        reads: Vec<i32>,
        calls: Vec<[i32; 5]>,
        replies: [i32; 2],
    }

    impl Trace for Probe {}

    impl Batch for Probe {
        fn path(&mut self, i: i32) -> Option<&[u16]> {
            self.reads.push(i);
            self.paths.get(i as usize).map(Vec::as_slice)
        }

        fn judge(
            &mut self,
            rule: i32,
            count: i32,
            owner: i32,
            scoped: i32,
            registered: i32,
        ) -> i32 {
            self.calls.push([rule, count, owner, scoped, registered]);
            self.replies[self.calls.len() - 1]
        }
    }

    fn batch(paths: &[&str]) -> Probe {
        Probe {
            paths: paths.iter().map(|s| s.encode_utf16().collect()).collect(),
            ..Probe::default()
        }
    }

    const DEBT: &str = "D5/X_Assumptions/AxiomDebt.lean";

    #[test]
    fn exact_utf16_owner_in_this_batch_only() {
        let exact: Vec<_> = DEBT.encode_utf16().collect();
        assert!(is_owner(&exact));
        assert!(!is_owner(&exact[..exact.len() - 1]));
        for unit in [0, 0xd800, 0x144] {
            let mut changed = exact.clone();
            changed[0] = unit;
            assert!(!is_owner(&changed));
        }
        for (paths, owner, registered) in [
            ([DEBT, "D5/A.lean"], 0, 1),
            (["D5/A.lean", DEBT], 1, 1),
            (
                [
                    "D5/X_Assumptions/AxiomDebt.lean\0",
                    "D5/X_Assumptions/axiomDebt.lean",
                ],
                -1,
                0,
            ),
        ] {
            let mut b = batch(&paths);
            assert_eq!(run(&mut b, 2, true, true, true), 0);
            assert_eq!(b.reads, [0, 1]);
            assert_eq!(
                b.calls,
                [[2, 2, owner, 1, registered], [20, 2, owner, 1, registered]]
            );
        }
    }

    #[test]
    fn invalid_input_stops_before_dispatch() {
        for count in [i32::MIN, -1, 0] {
            let mut b = Probe::default();
            assert_eq!(run(&mut b, count, true, true, true), -1);
            assert!(b.reads.is_empty() && b.calls.is_empty());
        }
        for paths in [&[DEBT, DEBT, "later"][..], &["ok", "", "later"], &["ok"]] {
            let mut b = batch(paths);
            assert_eq!(run(&mut b, i32::MAX, true, true, true), -1);
            assert_eq!(b.reads, [0, 1]);
            assert!(b.calls.is_empty());
        }
    }

    #[test]
    fn every_provider_error_is_terminal() {
        for code in [i32::MIN, -1, 1, i32::MAX] {
            for index in [0, 1] {
                let mut b = batch(&["D5/B.lean"]);
                b.replies[index] = code;
                assert_eq!(run(&mut b, 1, true, true, true), -1);
                assert_eq!(b.calls.len(), index + 1);
            }
        }
    }

    #[test]
    fn missing_callbacks_and_bad_spans_refuse() {
        extern "C" fn read(_: i32, _: i32, _: i32, _: i32, _: *mut *const u16) -> i32 {
            1
        }
        extern "C" fn emit(_: i32, _: *const u16, _: i32) -> i32 {
            0
        }
        unsafe extern "C" fn unused(
            _: i32,
            _: i32,
            _: i32,
            _: i32,
            _: i32,
            _: Option<Read>,
            _: Option<Emit>,
        ) -> i32 {
            0
        }
        // SAFETY: no valid data span is returned and no buffer can be borrowed.
        unsafe {
            let check = scoped_report_proof_v1;
            assert_eq!(check(1, None, Some(emit), Some(unused)), -1);
            assert_eq!(check(1, Some(read), None, Some(unused)), -1);
            assert_eq!(check(1, Some(read), Some(emit), None), -1);
            assert_eq!(check(1, Some(read), Some(emit), Some(unused)), -1);
        }
        for (addr, len) in [(0, 1), (1, 1), (2, -1), (2, 0), (usize::MAX - 1, 1)] {
            assert!(!readable(addr, len));
        }
        assert!(readable(2, 1));
    }
}
