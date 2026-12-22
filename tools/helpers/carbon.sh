#!/usr/bin/env bash

SCRIPT=$( cd -- "$( dirname -- "${BASH_SOURCE[0]}" )" &> /dev/null && pwd )
source "${SCRIPT}/carbon/tools/environment.sh"
"${SCRIPT}/RustDedicated" "$@"