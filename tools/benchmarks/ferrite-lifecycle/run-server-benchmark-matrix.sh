#!/usr/bin/env bash
set -euo pipefail

usage() {
	cat <<'EOF'
Usage: run-server-benchmark-matrix.sh --unity-server <dir> --ferrite-server <dir> [options]

Runs unity, ferrite-generated and ferrite-reflection repeatedly and prints medians.

Options:
  --unity-server       Unity server directory
  --ferrite-server     Ferrite server directory
  --runs               Runs per mode (default: 5)
  --timeout            Startup timeout in seconds (default: 120)
  --steady-state       Seconds to sample after startup (default: 0)
  --graceful-shutdown  Seconds to wait for a graceful RCON quit (default: 5)
  --load-command       RCON command to send during steady state; repeat for multiple commands
  --load-interval      Seconds between load command batches (default: 1)
  --fps-command        RCON command used to sample FPS (default: avgfps; empty disables)
  --rcon-host          RCON host (default: 127.0.0.1)
  --rcon-port          RCON port (default: 28016)
  --rcon-timeout       RCON command timeout in seconds (default: 3)
  --identity           Server identity (default: my_server_identity)
  --seed               World seed (default: 1337)
  --world-size         World size (default: 4500)
  --server-arg         Extra server argument; repeat for multiple arguments
  --csv                Copy the raw per-run CSV to this path
  --help, -h           Show this help
EOF
}

unity_server=""
ferrite_server=""
runs=5
timeout_seconds=120
steady_state_seconds=0
graceful_shutdown_seconds=5
load_commands=()
load_interval_seconds=1
fps_command="avgfps"
rcon_host="127.0.0.1"
rcon_port=28016
rcon_timeout=3
identity="my_server_identity"
seed=1337
world_size=4500
csv_path=""
extra_args=()

while (($#)); do
	case "$1" in
		--unity-server)
			unity_server="$2"
			shift 2
			;;
		--ferrite-server)
			ferrite_server="$2"
			shift 2
			;;
		--runs)
			runs="$2"
			shift 2
			;;
		--timeout)
			timeout_seconds="$2"
			shift 2
			;;
		--steady-state)
			steady_state_seconds="$2"
			shift 2
			;;
		--graceful-shutdown)
			graceful_shutdown_seconds="$2"
			shift 2
			;;
		--load-command)
			load_commands+=("$2")
			shift 2
			;;
		--load-interval)
			load_interval_seconds="$2"
			shift 2
			;;
		--fps-command)
			fps_command="$2"
			shift 2
			;;
		--rcon-host)
			rcon_host="$2"
			shift 2
			;;
		--rcon-port)
			rcon_port="$2"
			shift 2
			;;
		--rcon-timeout)
			rcon_timeout="$2"
			shift 2
			;;
		--identity)
			identity="$2"
			shift 2
			;;
		--seed)
			seed="$2"
			shift 2
			;;
		--world-size)
			world_size="$2"
			shift 2
			;;
		--server-arg)
			extra_args+=("$2")
			shift 2
			;;
		--csv)
			csv_path="$2"
			shift 2
			;;
		--help|-h)
			usage
			exit 0
			;;
		*)
			echo "Unknown argument: $1" >&2
			usage >&2
			exit 2
			;;
	esac
done

if [[ -z "$unity_server" || -z "$ferrite_server" ]]; then
	usage >&2
	exit 2
fi

if ! [[ "$runs" =~ ^[1-9][0-9]*$ ]]; then
	echo "--runs must be a positive integer." >&2
	exit 2
fi

script_directory="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
runner="$script_directory/run-server-benchmark.sh"
temporary_csv="$(mktemp "${TMPDIR:-/tmp}/carbon-server-benchmark.XXXXXX.csv")"
cleanup() {
	rm -f "$temporary_csv"
}
trap cleanup EXIT

for mode in unity ferrite-generated ferrite-reflection; do
	if [[ "$mode" == "unity" ]]; then
		server_directory="$unity_server"
	else
		server_directory="$ferrite_server"
	fi

	for ((run = 1; run <= runs; run++)); do
		echo "=== $mode run $run/$runs"
		runner_args=(
			--mode "$mode"
			--server "$server_directory"
			--timeout "$timeout_seconds"
			--steady-state "$steady_state_seconds"
			--graceful-shutdown "$graceful_shutdown_seconds"
			--load-interval "$load_interval_seconds"
			--fps-command "$fps_command"
			--rcon-host "$rcon_host"
			--rcon-port "$rcon_port"
			--rcon-timeout "$rcon_timeout"
			--identity "$identity"
			--seed "$seed"
			--world-size "$world_size"
			--csv "$temporary_csv"
		)
		for load_command in "${load_commands[@]}"; do
			runner_args+=(--load-command "$load_command")
		done
		for extra_arg in "${extra_args[@]}"; do
			runner_args+=(--server-arg "$extra_arg")
		done
		bash "$runner" "${runner_args[@]}"
	done
done

if [[ -n "$csv_path" ]]; then
	cp "$temporary_csv" "$csv_path"
fi

echo
echo "=== medians"
awk -F, '
function unquote(value) {
	gsub(/^"|"$/, "", value);
	return value;
}
function add(mode, metric, value, key) {
	if (value ~ /^-?[0-9]+([.][0-9]+)?$/) {
		key = mode SUBSEP metric;
		counts[key]++;
		values[key, counts[key]] = value + 0;
	}
}
NR == 1 {
	for (i = 1; i <= NF; i++) {
		columns[unquote($i)] = i;
	}
	next;
}
{
	mode = unquote($columns["Mode"]);
	runs[mode]++;
	add(mode, "StartupMs", unquote($columns["StartupMs"]));
	add(mode, "PluginsReadyMs", unquote($columns["PluginsReadyMs"]));
	add(mode, "PeakWorkingSetMB", unquote($columns["PeakWorkingSetMB"]));
	add(mode, "SteadyStateWorkingSetMB", unquote($columns["SteadyStateWorkingSetMB"]));
	add(mode, "SteadyStateCpuCores", unquote($columns["SteadyStateCpuCores"]));
	add(mode, "SteadyStateCpuPercent", unquote($columns["SteadyStateCpuPercent"]));
	add(mode, "SteadyStateLoadCommands", unquote($columns["SteadyStateLoadCommands"]));
	add(mode, "SteadyStateFps", unquote($columns["SteadyStateFps"]));
	add(mode, "SteadyStateFpsMin", unquote($columns["SteadyStateFpsMin"]));
	add(mode, "SteadyStateFrameMs", unquote($columns["SteadyStateFrameMs"]));
	add(mode, "FallbackWarnings", unquote($columns["FallbackWarnings"]));
}
END {
	PROCINFO["sorted_in"] = "@ind_str_asc";
	split("StartupMs PluginsReadyMs PeakWorkingSetMB SteadyStateWorkingSetMB SteadyStateCpuCores SteadyStateCpuPercent SteadyStateLoadCommands SteadyStateFps SteadyStateFpsMin SteadyStateFrameMs FallbackWarnings", metrics, " ");
	for (mode in runs) {
		printf "%s (%d runs)\n", mode, runs[mode];
		for (i = 1; i <= length(metrics); i++) {
			metric = metrics[i];
			key = mode SUBSEP metric;
			count = counts[key];
			if (!count) {
				printf "  %-26s %s\n", metric, "n/a";
				continue;
			}
			delete samples;
			for (j = 1; j <= count; j++) {
				samples[j] = values[key, j];
			}
			asort(samples);
			median = (count % 2) ? samples[(count + 1) / 2] : (samples[count / 2] + samples[count / 2 + 1]) / 2;
			printf "  %-26s %.1f\n", metric, median;
		}
	}
}' "$temporary_csv"
