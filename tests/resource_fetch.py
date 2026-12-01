"""Exercise warm reads and verifier exit codes at the Scribe fetch process boundary."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile


def check(command, environment, expected):
    result = subprocess.run(command, env=environment, capture_output=True, text=True)
    assert result.returncode == expected, (result.returncode, result.stdout, result.stderr)
    return result.stdout


def main(binary, dll):
    digest = hashlib.sha256(b"[]").hexdigest()
    with tempfile.TemporaryDirectory() as work:
        directory = Path(work)
        pack = directory / "scribe-resources.zip"
        with zipfile.ZipFile(pack, "w") as archive:
            archive.writestr("manifest.json", json.dumps({
                "schema": "trureturing.scribe.resource-pack", "version": 3,
                "entryCount": 0, "entries": [], "totalSha256": digest,
            }))
        original = pack.read_bytes()
        env = os.environ | {"SCRIBE_RELEASE_REPO": "sample/private"}
        fetched = [binary, "fetch", dll, digest, "--out", str(directory)]
        def verify(wanted):
            return [binary, "verify", dll, wanted, str(directory / "status"), str(pack)]

        output = check(fetched, env, 0)
        assert f"resources verify: entries=0 totalSha256={digest}" in output
        assert f"SCRIBE_RELEASE fetched file={pack.resolve()} digest={digest}" in output
        check([*fetched[:3], "0" * 64, *fetched[4:]], env, 1)
        check([*fetched, "--prefix", "bad..tag"], env, 2)
        check([*fetched, "--out", "duplicate"], env, 2)
        check([*fetched[:4], "--out", ""], env, 2)
        check(verify(digest), env, 0)
        assert (directory / "status").read_text() == f"resources verify: entries=0 totalSha256={digest}\n"
        check(verify("0" * 64), env, 1)
        assert (directory / "status").read_text() == "1" and pack.read_bytes() == original
        pack.write_bytes(b"invalid ZIP")
        check(fetched, env, 2)
        check(verify(digest), env, 2)
        assert (directory / "status").read_text() == "2" and pack.read_bytes() == b"invalid ZIP"


if __name__ == "__main__":
    main(*sys.argv[1:])
