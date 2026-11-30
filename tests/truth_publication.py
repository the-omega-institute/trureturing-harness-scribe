"""Replay a verified publication record against the distributed Rust command."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys

binary, record_path = sys.argv[1:]
record_bytes = Path(record_path).read_bytes()
record = json.loads(record_bytes)
record_hash = hashlib.sha256(record_bytes).hexdigest()
repo = "the-omega-institute/trureturing"
source = record["source_commit"]
producer = record["producer_commit"]
fields = [repo, "refs/heads/dev", "true", "workflow_run", repo, "success",
          source, producer, record_hash, source, producer, record_hash]
cases = [
    ("successful report", {}, 0),
    ("scheduled release", {3: "schedule", 4: "", 5: ""}, 0),
    ("manual release", {3: "workflow_dispatch", 4: "", 5: ""}, 0),
    ("other host", {0: "other/repository"}, 1),
    ("other ref", {1: "refs/heads/integration"}, 1),
    ("unprotected ref", {2: "false"}, 1),
    ("other report source", {4: "other/repository"}, 1),
    ("unsuccessful report", {5: "failure"}, 1),
    ("other frozen source", {9: "0" * 40}, 1),
    ("other producer", {10: "0" * 40}, 1),
    ("other downloaded record", {11: "0" * 64}, 1),
    ("missing verified record", {8: ""}, 2),
]
for name, changes, expected in cases:
    args = fields.copy()
    for index, value in changes.items():
        args[index] = value
    result = subprocess.run([binary, *args], capture_output=True, text=True)
    if result.returncode != expected:
        raise SystemExit(f"{name}: expected {expected}, received {result.returncode}: {result.stderr}")
print(f"{len(cases)} publication cases passed; record SHA-256 {record_hash}")
