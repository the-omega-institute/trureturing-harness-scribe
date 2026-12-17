"""Replay sealed, internally rehashed examples through both production CLIs."""
from pathlib import Path
import hashlib
import json
import subprocess
import sys
import tempfile


def wire(value):
    return (json.dumps(value, sort_keys=True) + "\n").encode()


def digest(data):
    return "sha256:" + hashlib.sha256(data).hexdigest()


def seal(root, case):
    source = dict(source_commit="a" * 40, source_tree="b" * 40, source_repo="example/host")
    producer = dict(package_commit="c" * 40, package_repo="example/producer", read_only=True)
    address = digest(b"type")
    path = "A.lean"
    identity = dict(declaration_name_key="example", kind="theorem")
    measured = dict(**identity, libraries=["OmegaInit"], axioms=[], statement_type_address=address,
                    official_statement_type_address=address)
    declaration = dict(**identity, statement_id=address, axioms=[], libraries=["OmegaInit"],
                       omega_only_axiom_free=True, strict_omega=measured)
    node = dict(repo_path=path, declarations=[declaration], freeze_status="frozen",
                frozen_node_id=address, node_axiom_closure=[],
                prerequisite_frozen_node_ids=[address] if case == "cycle" else [])
    export = dict(schema="stratalint.truth-export", schema_version=2, nodes=[node],
                  dialect="stratalint.truth-export.v2", producer="TruthExportCommand",
                  source_commit=source["source_commit"], source_tree=source["source_tree"])
    if case == "source":
        export["source_commit"] = "d" * 40
    graph_node = dict(depth=int(case == "depth"), gid=None, module_name="A", repo_path=path, state="closed",
                      strict_omega_declarations=[declaration],
                      omega_only_axiom_free_declarations=[dict(**identity, statement_id=address)])
    if case == "marker":
        del graph_node["omega_only_axiom_free_declarations"]
    if case == "pair":
        graph_node["strict_omega_declarations"] = [dict(declaration, axioms=["propext"])]
    row = dict(kind="theorem", name_key="example", type_sha256=address if case != "address" else digest(b"other"))
    module = dict(declarations=[row] * (2 if case == "duplicate" else 1), module="A", source_path=path)
    raw = wire(dict(modules=[module], schema="stratalint-raw-lean-report-v4"))
    graph = dict(schema="stratalint.truth-graph.v1", schema_version=1, deferred_layers=["digestion"],
                 documents=dict(describe_nodes=[], document_nodes=[],
                                document_edges=dict(dependency=[], narrative_reference=[])),
                 joins=dict(truth_anchors=[]),
                 provenance=dict(dependency_granularity="module-import", lean_report_digest=digest(raw),
                                 snapshot=dict(content_digest=address, materializer="repository-snapshot-v1"),
                                 truth_root_sha256=address),
                 truth=dict(edges=[], nodes=[graph_node], open_blockers=[],
                            state_counts=dict(open=0, closed=1, tail=0, semantic=0)))
    snapshot = dict(**source, schema="source-snapshot", lean_toolchain="test", mathlib_rev="c" * 40,
                    producer_package_commit=producer["package_commit"], truth_graph_sha256=digest(wire(graph)),
                    dag_md_sha256=address, raw_lean_report_sha256=digest(raw),
                    declarations_sha256=digest(wire(export)))
    if case == "snapshot":
        snapshot["raw_lean_report_sha256"] = address
    payload = dict(source_snapshot=wire(snapshot), truth_graph=wire(graph), raw_lean_report=raw,
                   truth_export=wire(export), blueprint_index=b"{}")
    artifacts = {}
    for name, data in payload.items():
        file = name.replace("_", "-") + (".json" if name == "raw_lean_report" else ".v1.json")
        (root / file).write_bytes(data)
        artifacts[name] = dict(file=file, sha256=digest(data))
    sums = "".join(f"{row['sha256'][7:]}  {row['file']}\n"
                   for row in sorted(artifacts.values(), key=lambda row: row["file"])).encode()
    (root / "SHA256SUMS").write_bytes(sums)
    expected = digest(sums)
    manifest = dict(artifacts=artifacts, producer=producer, source=source,
                    schema="truth-release-scheduled", produced_at="test", sha256sums_digest=expected,
                    trust=dict(commit_on_protected_dev=True, required_checks=[]))
    (root / "release-manifest.v1.json").write_bytes(wire(manifest))
    record = dict(schema="truth-release-publication.v1", bundle_ref=expected, release_digest=expected,
                  source_commit=source["source_commit"], source_tree=source["source_tree"],
                  producer_commit="d" * 40 if case == "producer" else producer["package_commit"])
    if case != "legacy":
        (root / "truth-release-publication.v1.json").write_bytes(wire(record))
    if case == "missing":
        (root / "blueprint-index.v1.json").unlink()
    if case == "damaged":
        (root / "blueprint-index.v1.json").write_bytes(b"changed")
    return expected


def main(native, managed):
    for case in ["valid", "legacy", "source", "snapshot", "producer", "marker", "pair",
                 "depth", "cycle", "address", "duplicate", "missing", "damaged"]:
        with tempfile.TemporaryDirectory() as temp:
            digest = seal(Path(temp), case)
            expected = 0 if case in ("valid", "legacy") else 2
            for command in ([native], ["dotnet", managed]):
                result = subprocess.run([*command, temp, digest], capture_output=True)
                if result.returncode != expected or (not expected and result.stdout.strip() != digest.encode()):
                    raise RuntimeError((case, command, result.returncode, result.stdout, result.stderr))
            print(case, expected)


if __name__ == "__main__":
    main(*sys.argv[1:])
