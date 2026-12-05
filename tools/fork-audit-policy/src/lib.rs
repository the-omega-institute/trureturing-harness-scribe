mod policy;

#[no_mangle]
pub extern "C" fn trureturing_fork_audit_requires_registration(
    compiled_theorem: u8,
    in_statement: u8,
    private_name: u8,
    current_public_source: u8,
    baseline_public_source: u8,
    validated_refutation: u8,
) -> u8 {
    u8::from(policy::requires_registration(
        compiled_theorem != 0,
        in_statement != 0,
        private_name != 0,
        current_public_source != 0,
        baseline_public_source != 0,
        validated_refutation != 0,
    ))
}

#[cfg(test)]
mod tests {
    use super::trureturing_fork_audit_requires_registration;

    #[test]
    fn requires_registration_for_the_single_eligible_row() {
        for row in 0..64u8 {
            let fact = |index: u32| (row >> index) & 1;
            assert_eq!(
                trureturing_fork_audit_requires_registration(
                    fact(0),
                    fact(1),
                    fact(2),
                    fact(3),
                    fact(4),
                    fact(5),
                ),
                u8::from(row == 0b001011),
                "row {row:06b}",
            );
        }
    }
}
