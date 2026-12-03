#!/usr/bin/env bash
set -euo pipefail
component="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
[[ "${1:-}" == emit ]] || { echo 'usage: scribe.sh emit' >&2; exit 2; }
exec "$component/bin/trureturing-scribe" emit
