#!/usr/bin/env bash

# Builds Carbon, Carbon Vanilla and Carbon for Ferrite (skipped when the Rust branch has no preloader)
set -euo pipefail

BASE="$(cd -- "$(dirname "$0")" >/dev/null 2>&1 && pwd -P)"

"${BASE}/build.sh" "$@"
"${BASE}/build.sh" "$@" -vanilla
"${BASE}/build.sh" "$@" -ferrite -optional
