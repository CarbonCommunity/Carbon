#!/usr/bin/env bash

SCRIPT=$( cd -- "$( dirname -- "${BASH_SOURCE[0]}" )" &> /dev/null && pwd )
exec "${SCRIPT}/RustDedicated" "$@"
