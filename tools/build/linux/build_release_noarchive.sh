#!/usr/bin/env bash

set -euo pipefail

BASE="$(cd -- "$(dirname "$0")" >/dev/null 2>&1 && pwd -P)"

bash "${BASE}/_build_all.sh" ReleaseUnix auto auto -noarchive "$@"
