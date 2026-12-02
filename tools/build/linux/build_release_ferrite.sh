#!/usr/bin/env bash

# Carbon for Ferrite, Rust's .NET 11 server
set -euo pipefail

BASE="$(cd -- "$(dirname "$0")" >/dev/null 2>&1 && pwd -P)"

"${BASE}/build.sh" ReleaseUnix EDGE edge_build -ferrite "$@"
