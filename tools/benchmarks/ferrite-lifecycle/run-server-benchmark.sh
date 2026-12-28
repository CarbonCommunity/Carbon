#!/usr/bin/env bash
set -euo pipefail

usage() {
	cat <<'EOF'
Usage: run-server-benchmark.sh --mode <unity|ferrite-reflection|ferrite-generated> --server <directory> [options]

Options:
  --mode, -m          Benchmark mode: unity, ferrite-reflection, ferrite-generated
  --server, -s        Server directory containing RustDedicated.exe
  --executable, -e    Server executable name (default: RustDedicated.exe)
  --timeout, -t       Startup timeout in seconds (default: 120)
  --steady-state, -w  Seconds to sample after startup (default: 0)
  --graceful-shutdown Seconds to wait for a graceful RCON quit before force kill (default: 5)
  --csv               Append the result to this CSV file
  --identity          Server identity (default: my_server_identity)
  --hostname          Server hostname (default: LifecycleBenchmark)
  --port              Server port (default: 28015)
  --rcon-host         RCON host (default: 127.0.0.1)
  --rcon-port         RCON port (default: 28016)
  --rcon-password     RCON password (default: generated per run)
  --rcon-timeout      RCON command timeout in seconds (default: 3)
  --load-command      RCON command to send during steady state; repeat for multiple commands
  --load-interval     Seconds between load command batches (default: 1)
  --fps-command       RCON command used to sample FPS (default: avgfps; empty disables)
  --max-players       Max players (default: 1)
  --seed              World seed (default: 1337)
  --world-size        World size (default: 4500)
  --server-arg        Extra server argument; repeat for multiple arguments
  --help, -h          Show this help
EOF
}

mode=""
server_directory=""
executable="RustDedicated.exe"
timeout_seconds=120
steady_state_seconds=0
graceful_shutdown_seconds=5
csv_path=""
identity="my_server_identity"
hostname="LifecycleBenchmark"
port=28015
rcon_host="127.0.0.1"
rcon_port=28016
rcon_password=""
rcon_timeout=3
load_commands=()
load_interval_seconds=1
fps_command="avgfps"
max_players=1
seed=1337
world_size=4500
extra_args=()

while (($#)); do
	case "$1" in
		--mode|-m)
			mode="$2"
			shift 2
			;;
		--server|-s)
			server_directory="$2"
			shift 2
			;;
		--executable|-e)
			executable="$2"
			shift 2
			;;
		--timeout|-t)
			timeout_seconds="$2"
			shift 2
			;;
		--steady-state|-w)
			steady_state_seconds="$2"
			shift 2
			;;
		--graceful-shutdown)
			graceful_shutdown_seconds="$2"
			shift 2
			;;
		--csv)
			csv_path="$2"
			shift 2
			;;
		--identity)
			identity="$2"
			shift 2
			;;
		--hostname)
			hostname="$2"
			shift 2
			;;
		--port)
			port="$2"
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
		--rcon-password)
			rcon_password="$2"
			shift 2
			;;
		--rcon-timeout)
			rcon_timeout="$2"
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
		--max-players)
			max_players="$2"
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

if [[ -z "$mode" || -z "$server_directory" ]]; then
	usage >&2
	exit 2
fi

case "$mode" in
	unity|ferrite-reflection|ferrite-generated)
		;;
	*)
		echo "Invalid mode: $mode" >&2
		exit 2
		;;
esac

if ! [[ "$timeout_seconds" =~ ^[1-9][0-9]*$ ]]; then
	echo "--timeout must be a positive integer." >&2
	exit 2
fi
if ! [[ "$steady_state_seconds" =~ ^[0-9]+$ ]]; then
	echo "--steady-state must be a non-negative integer." >&2
	exit 2
fi
if ! [[ "$graceful_shutdown_seconds" =~ ^[0-9]+$ ]]; then
	echo "--graceful-shutdown must be a non-negative integer." >&2
	exit 2
fi
if ! [[ "$load_interval_seconds" =~ ^[1-9][0-9]*$ ]]; then
	echo "--load-interval must be a positive integer." >&2
	exit 2
fi
if ! [[ "$rcon_timeout" =~ ^[0-9]+([.][0-9]+)?$ ]]; then
	echo "--rcon-timeout must be a number." >&2
	exit 2
fi

script_directory="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repository_root="$(cd "$script_directory/../../.." && pwd)"
rcon_project="$repository_root/src/Carbon.Tools/Carbon.RconCli/Carbon.RconCli.csproj"
rcon_assembly="$repository_root/src/Carbon.Tools/Carbon.RconCli/bin/Release/net10.0/Carbon.RconCli.dll"
rcon_dotnet=""
if [[ -n "${DOTNET:-}" ]]; then
	rcon_dotnet="$DOTNET"
elif command -v dotnet >/dev/null 2>&1; then
	rcon_dotnet="$(command -v dotnet)"
elif command -v dotnet.exe >/dev/null 2>&1; then
	rcon_dotnet="$(command -v dotnet.exe)"
fi
if [[ ! -f "$rcon_project" ]]; then
	echo "Warning: RCON CLI project was not found at $rcon_project; steady-state FPS and graceful shutdown will be skipped." >&2
elif [[ -z "$rcon_dotnet" ]]; then
	echo "Warning: dotnet was not found; steady-state FPS and graceful shutdown will be skipped." >&2
else
	if ! build_output="$("$rcon_dotnet" build "$rcon_project" -c Release --nologo -v:q 2>&1)"; then
		echo "Warning: failed to build RCON CLI; steady-state FPS and graceful shutdown will be skipped." >&2
		printf '%s\n' "$build_output" >&2
		rcon_dotnet=""
	elif [[ ! -f "$rcon_assembly" ]]; then
		echo "Warning: RCON CLI assembly was not found at $rcon_assembly; steady-state FPS and graceful shutdown will be skipped." >&2
		rcon_dotnet=""
	fi
fi

csv_header='Timestamp,Mode,Server,StartupMs,StartupCpuMs,PluginsReadyMs,PluginCount,SteadyStateSeconds,SteadyStateWorkingSetMB,SteadyStateCpuMs,SteadyStateCpuPercent,SteadyStateCpuCores,SteadyStateLoadCommands,SteadyStateFps,SteadyStateFpsMin,SteadyStateFrameMs,SteadyStateFpsSamples,ExitedEarly,Timeout,PeakWorkingSetMB,FallbackWarnings,ShutdownGraceful,OutputDirectory'
if [[ -n "$csv_path" && -f "$csv_path" && -s "$csv_path" ]]; then
	IFS= read -r existing_header <"$csv_path" || true
	if [[ "$existing_header" != "$csv_header" ]]; then
		echo "CSV header does not match this runner version; use a new --csv path." >&2
		exit 2
	fi
fi

if [[ -z "$rcon_password" ]]; then
	rcon_password="lifecycle-$(date +%s)-$RANDOM$RANDOM"
fi

if command -v cygpath >/dev/null 2>&1; then
	server_directory="$(cygpath -u "$server_directory")"
fi

if ! server_directory="$(cd "$server_directory" && pwd)"; then
	echo "Server directory was not found." >&2
	exit 1
fi

executable_path="$server_directory/$executable"
if [[ ! -f "$executable_path" ]]; then
	echo "Server executable was not found: $executable_path" >&2
	exit 1
fi

run_directory="$(mktemp -d "${TMPDIR:-/tmp}/carbon-lifecycle-benchmark.XXXXXX")"
stdout_path="$run_directory/stdout.log"
stderr_path="$run_directory/stderr.log"
started_marker="$run_directory/started"
touch "$started_marker"

previous_mode_set=0
previous_mode=""
if [[ -n "${CARBON_FERRITE_LIFECYCLE+x}" ]]; then
	previous_mode_set=1
	previous_mode="$CARBON_FERRITE_LIFECYCLE"
fi

server_pid=""
server_winpid=""
peak_working_set_mb=0
current_working_set_mb=0
shutdown_graceful=0
server_ready=0

rcon_command() {
	if [[ -z "$rcon_dotnet" || ! -f "$rcon_assembly" ]]; then
		return 1
	fi

	DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-Major}" "$rcon_dotnet" "$rcon_assembly" \
		--host "$rcon_host" \
		--port "$rcon_port" \
		--password "$rcon_password" \
		--timeout "$rcon_timeout" \
		--command "$1"
}

server_running() {
	if [[ -n "$server_winpid" ]] && command -v tasklist >/dev/null 2>&1; then
		tasklist //FI "PID eq $server_winpid" //FO CSV //NH 2>/dev/null | grep -q "$server_winpid"
		return
	fi

	[[ -n "$server_pid" ]] && kill -0 "$server_pid" 2>/dev/null
}

winpid_for() {
	local msys_pid="$1"
	local direct child
	direct="$(ps -W | awk -v pid="$msys_pid" '$1 == pid { print $4; exit }')"
	child="$(ps -W | awk -v pid="$msys_pid" '$2 == pid { print $4; exit }')"
	if [[ -n "$child" ]]; then
		printf '%s\n' "$child"
	else
		printf '%s\n' "$direct"
	fi
}

read_appended() {
	local path="$1"
	local offset="$2"
	if [[ ! -f "$path" ]]; then
		return 0
	fi

	local size
	size="$(stat -c %s "$path" 2>/dev/null || echo 0)"
	if (( offset > size )); then
		offset=0
	fi
	tail -c "+$((offset + 1))" "$path" 2>/dev/null || true
}

stop_server() {
	if [[ -n "$server_pid" ]] && kill -0 "$server_pid" 2>/dev/null; then
		if [[ -z "$server_winpid" ]]; then
			server_winpid="$(winpid_for "$server_pid" || true)"
		fi
		if [[ -n "$server_winpid" ]]; then
			if (( graceful_shutdown_seconds > 0 && server_ready )); then
				rcon_command "server.save" >/dev/null 2>&1 || true
				local shutdown_deadline=$(( $(date +%s) + graceful_shutdown_seconds ))
				local quit_sent=0
				while (( $(date +%s) < shutdown_deadline )); do
					if ! server_running; then
						shutdown_graceful=1
						break
					fi
					if (( quit_sent == 0 )); then
						if rcon_command "quit" >/dev/null 2>&1; then
							quit_sent=1
						fi
					fi
					if ! server_running; then
						shutdown_graceful=1
						break
					fi
					sleep 1
				done
			fi
			if server_running && command -v taskkill >/dev/null 2>&1; then
				taskkill //F //T //PID "$server_winpid" >/dev/null 2>&1 || true
				shutdown_graceful=0
			fi
		fi
		kill -9 "$server_pid" 2>/dev/null || true
	fi
	if [[ -n "$server_pid" ]]; then
		wait "$server_pid" 2>/dev/null || true
	fi
	server_pid=""
	server_winpid=""
}

cleanup() {
	stop_server
	if (( previous_mode_set )); then
		export CARBON_FERRITE_LIFECYCLE="$previous_mode"
	else
		unset CARBON_FERRITE_LIFECYCLE || true
	fi
}

on_signal() {
	cleanup
	exit 130
}

trap cleanup EXIT
trap on_signal INT TERM

sample_memory() {
	if [[ -z "$server_winpid" ]]; then
		return 0
	fi

	local raw memory_field memory_kb memory_mb
	raw="$(tasklist //FI "PID eq $server_winpid" //FO CSV //NH 2>/dev/null | head -n 1 || true)"
	if [[ -z "$raw" ]]; then
		return 0
	fi

	memory_field="${raw##*,}"
	memory_kb="${memory_field//[^0-9]/}"
	if [[ -z "$memory_kb" ]]; then
		return 0
	fi

	memory_mb=$((memory_kb / 1024))
	current_working_set_mb=$memory_mb
	if (( memory_mb > peak_working_set_mb )); then
		peak_working_set_mb=$memory_mb
	fi
}

cpu_time_ms() {
	if [[ -z "$server_winpid" ]]; then
		return 1
	fi

	local wmic_exe="wmic"
	if [[ -x "/c/Windows/System32/wbem/wmic.exe" ]]; then
		wmic_exe="/c/Windows/System32/wbem/wmic.exe"
	fi
	if ! command -v "$wmic_exe" >/dev/null 2>&1 && [[ ! -x "$wmic_exe" ]]; then
		return 1
	fi

	local raw value
	raw="$("$wmic_exe" process where "ProcessId=$server_winpid" get KernelModeTime,UserModeTime /format:csv 2>/dev/null | tr -d '\r' || true)"
	value="$(printf '%s\n' "$raw" | awk -F, '
		NF >= 3 {
			kernel = $2
			user = $3
			gsub(/[^0-9]/, "", kernel)
			gsub(/[^0-9]/, "", user)
			if (kernel != "" && user != "") {
				printf "%.0f\n", (kernel + user) / 10000
				exit
			}
		}')"
	if [[ ! "$value" =~ ^[0-9]+$ ]]; then
		return 1
	fi

	printf '%s\n' "$value"
}

startup_complete() {
	if [[ -f "$stdout_path" ]] && grep -aq 'Server startup complete' "$stdout_path" 2>/dev/null; then
		return 0
	fi

	local core_log="$server_directory/carbon/logs/Carbon.Core.log"
	if [[ -f "$core_log" ]]; then
		local core_text
		core_text="$(read_appended "$core_log" "$core_log_offset")"
		if grep -q 'Server startup complete' <<<"$core_text"; then
			return 0
		fi
	fi

	local local_logs="$server_directory/local/logs"
	if [[ -d "$local_logs" ]]; then
		local log
		while IFS= read -r -d '' log; do
			if grep -aq 'Server startup complete' "$log" 2>/dev/null; then
				return 0
			fi
		done < <(find "$local_logs" -maxdepth 1 -type f -name 'server-*.log' -newer "$started_marker" -print0 2>/dev/null)
	fi

	return 1
}

core_log="$server_directory/carbon/logs/Carbon.Core.log"
core_log_offset=0
if [[ -f "$core_log" ]]; then
	core_log_offset="$(stat -c %s "$core_log" 2>/dev/null || echo 0)"
fi

if [[ "$mode" == "ferrite-reflection" ]]; then
	export CARBON_FERRITE_LIFECYCLE=reflection
else
	unset CARBON_FERRITE_LIFECYCLE || true
fi

server_args=(
	-batchmode
	-nographics
	+server.identity "$identity"
	+server.hostname "$hostname"
	+server.maxplayers "$max_players"
	+server.port "$port"
	+rcon.port "$rcon_port"
	+rcon.password "$rcon_password"
	+rcon.web 1
	+server.saveinterval 0
	+server.seed "$seed"
	+server.worldsize "$world_size"
)
server_args+=("${extra_args[@]}")

timestamp="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
start_ms="$(date +%s%3N)"

(
	cd "$server_directory"
	exec "./$executable" "${server_args[@]}"
) >"$stdout_path" 2>"$stderr_path" &
server_pid=$!

for _ in {1..20}; do
	server_winpid="$(winpid_for "$server_pid" || true)"
	if [[ -n "$server_winpid" ]]; then
		break
	fi
	sleep 0.05
done

startup_ms=""
exited_early=0
timed_out=0
last_memory_sample=0

while :; do
	if ! kill -0 "$server_pid" 2>/dev/null; then
		wait "$server_pid" 2>/dev/null || true
		exited_early=1
		break
	fi

	if [[ -z "$server_winpid" ]]; then
		server_winpid="$(winpid_for "$server_pid" || true)"
	fi

	now_ms="$(date +%s%3N)"
	if (( now_ms - last_memory_sample >= 1000 )); then
		sample_memory
		last_memory_sample="$now_ms"
	fi

	if startup_complete; then
		startup_ms=$((now_ms - start_ms))
		server_ready=1
		break
	fi

	if (( now_ms - start_ms >= timeout_seconds * 1000 )); then
		timed_out=1
		break
	fi

	sleep 0.25
done

startup_cpu_ms="$(cpu_time_ms || true)"
steady_state_working_set_mb=""
steady_state_cpu_ms=""
steady_state_cpu_percent=""
steady_state_cpu_cores=""
steady_state_load_commands=0
steady_state_fps=""
steady_state_fps_min=""
steady_state_frame_ms=""
steady_state_fps_samples=0
fps_samples=()

if (( steady_state_seconds > 0 )) && [[ -n "$startup_ms" ]]; then
	steady_start_ms="$(date +%s%3N)"
	steady_start_cpu_ms="$(cpu_time_ms || true)"
	for ((i = 0; i < steady_state_seconds; i++)); do
		sample_memory
		if (( ${#load_commands[@]} > 0 )) && (( i % load_interval_seconds == 0 )); then
			for load_command in "${load_commands[@]}"; do
				if rcon_command "$load_command" >/dev/null 2>&1; then
					steady_state_load_commands=$((steady_state_load_commands + 1))
				fi
			done
		fi
		if [[ -n "$fps_command" ]]; then
			fps_response="$(rcon_command "$fps_command" 2>/dev/null || true)"
			fps_response="$(printf '%s\n' "$fps_response" | sed -E 's/\x1b\[[0-9;]*m//g' || true)"
			if [[ "$fps_response" =~ ([0-9]+([.][0-9]+)?) ]]; then
				fps_samples+=("${BASH_REMATCH[1]}")
			fi
		fi
		sleep 1
	done

	steady_end_ms="$(date +%s%3N)"
	steady_end_cpu_ms="$(cpu_time_ms || true)"
	steady_state_working_set_mb="$current_working_set_mb"
	if [[ -n "$steady_start_cpu_ms" && -n "$steady_end_cpu_ms" ]]; then
		steady_state_cpu_ms=$((steady_end_cpu_ms - steady_start_cpu_ms))
		wall_ms=$((steady_end_ms - steady_start_ms))
		if (( wall_ms > 0 )); then
			steady_state_cpu_cores="$(awk -v cpu="$steady_state_cpu_ms" -v wall="$wall_ms" 'BEGIN { printf "%.2f", cpu / wall }')"
			steady_state_cpu_percent="$(awk -v cpu="$steady_state_cpu_ms" -v wall="$wall_ms" 'BEGIN { printf "%.1f", cpu / wall * 100 }')"
		fi
	fi
	if (( ${#fps_samples[@]} > 0 )); then
		steady_state_fps_samples=${#fps_samples[@]}
		steady_state_fps="$(printf '%s\n' "${fps_samples[@]}" | sort -n | awk '
			NF { values[++count] = $1 }
			END {
				if (!count) exit
				if (count % 2) printf "%.1f", values[(count + 1) / 2]
				else printf "%.1f", (values[count / 2] + values[count / 2 + 1]) / 2
			}')"
		steady_state_fps_min="$(printf '%s\n' "${fps_samples[@]}" | sort -n | awk 'NF { printf "%.1f", $1; exit }')"
		steady_state_frame_ms="$(awk -v fps="$steady_state_fps" 'BEGIN { if (fps > 0) printf "%.2f", 1000 / fps }')"
	fi
fi

sample_memory
stop_server

core_text="$(read_appended "$core_log" "$core_log_offset")"

fallback_warnings="$(
	{
		cat "$stdout_path" "$stderr_path" 2>/dev/null || true
		printf '%s\n' "$core_text"
	} | grep -E 'FER3002|has no generated lifecycle table' \
		| sed -E 's/\x1b\[[0-9;]*m//g; s/^\[[^]]*\][[:space:]]*\[[A-Z]+\][[:space:]]*//' \
		| sed -E 's/^[[:space:]]+//; s/[[:space:]]+$//' \
		| sort -u \
		| wc -l || true
)"
fallback_warnings="${fallback_warnings//[^0-9]/}"

batch_line="$(printf '%s\n' "$core_text" | grep -aE 'Batch completed! OSI on [0-9]+ plugins' | tail -n 1 || true)"
if [[ -z "$batch_line" ]]; then
	batch_line="$(grep -aE 'Batch completed! OSI on [0-9]+ plugins' "$stdout_path" 2>/dev/null | tail -n 1 || true)"
fi

plugin_count=""
plugins_ready_ms=""
if [[ -n "$batch_line" ]]; then
	plugin_count="$(printf '%s\n' "$batch_line" | grep -oE 'OSI on [0-9]+ plugins' | grep -oE '[0-9]+' | tail -n 1 || true)"
	if [[ "$batch_line" =~ \[([0-9]{4})\.([0-9]{2})\.([0-9]{2})\ ([0-9]{2}:[0-9]{2}:[0-9]{2})\] ]]; then
		batch_timestamp="${BASH_REMATCH[1]}-${BASH_REMATCH[2]}-${BASH_REMATCH[3]} ${BASH_REMATCH[4]}"
		batch_ms="$(date -d "$batch_timestamp" +%s%3N 2>/dev/null || true)"
		if [[ -n "$batch_ms" ]]; then
			plugins_ready_ms=$((batch_ms - start_ms))
		fi
	elif [[ "$batch_line" =~ \[([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]+Z)\] ]]; then
		batch_ms="$(date -d "${BASH_REMATCH[1]}" +%s%3N 2>/dev/null || true)"
		if [[ -n "$batch_ms" ]]; then
			plugins_ready_ms=$((batch_ms - start_ms))
		fi
	fi
fi

if [[ -z "$startup_ms" ]]; then
	startup_display=""
else
	startup_display="$startup_ms"
fi

printf 'Timestamp        : %s\n' "$timestamp"
printf 'Mode             : %s\n' "$mode"
printf 'Server           : %s\n' "$server_directory"
printf 'StartupMs        : %s\n' "$startup_display"
printf 'StartupCpuMs     : %s\n' "$startup_cpu_ms"
printf 'PluginsReadyMs   : %s\n' "$plugins_ready_ms"
printf 'PluginCount      : %s\n' "$plugin_count"
printf 'SteadyStateSecs  : %s\n' "$steady_state_seconds"
printf 'SteadyStateMemMB : %s\n' "$steady_state_working_set_mb"
printf 'SteadyStateCpuMs : %s\n' "$steady_state_cpu_ms"
printf 'SteadyStateCpuPct: %s\n' "$steady_state_cpu_percent"
printf 'SteadyStateCores : %s\n' "$steady_state_cpu_cores"
printf 'SteadyStateLoads : %s\n' "$steady_state_load_commands"
printf 'SteadyStateFps   : %s\n' "$steady_state_fps"
printf 'SteadyStateFpsMin: %s\n' "$steady_state_fps_min"
printf 'SteadyStateFrameMs: %s\n' "$steady_state_frame_ms"
printf 'SteadyStateFpsN  : %s\n' "$steady_state_fps_samples"
printf 'ExitedEarly      : %s\n' "$exited_early"
printf 'Timeout          : %s\n' "$timed_out"
printf 'PeakWorkingSetMB : %s\n' "$peak_working_set_mb"
printf 'FallbackWarnings : %s\n' "$fallback_warnings"
printf 'ShutdownGraceful : %s\n' "$shutdown_graceful"
printf 'OutputDirectory  : %s\n' "$run_directory"

csv_escape() {
	local value="$1"
	value="${value//\"/\"\"}"
	printf '"%s"' "$value"
}

if [[ -n "$csv_path" ]]; then
	if [[ ! -f "$csv_path" || ! -s "$csv_path" ]]; then
		printf '%s\n' "$csv_header" >>"$csv_path"
	fi
	printf '%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s\n' \
		"$(csv_escape "$timestamp")" \
		"$(csv_escape "$mode")" \
		"$(csv_escape "$server_directory")" \
		"$(csv_escape "$startup_display")" \
		"$(csv_escape "$startup_cpu_ms")" \
		"$(csv_escape "$plugins_ready_ms")" \
		"$(csv_escape "$plugin_count")" \
		"$(csv_escape "$steady_state_seconds")" \
		"$(csv_escape "$steady_state_working_set_mb")" \
		"$(csv_escape "$steady_state_cpu_ms")" \
		"$(csv_escape "$steady_state_cpu_percent")" \
		"$(csv_escape "$steady_state_cpu_cores")" \
		"$(csv_escape "$steady_state_load_commands")" \
		"$(csv_escape "$steady_state_fps")" \
		"$(csv_escape "$steady_state_fps_min")" \
		"$(csv_escape "$steady_state_frame_ms")" \
		"$(csv_escape "$steady_state_fps_samples")" \
		"$(csv_escape "$exited_early")" \
		"$(csv_escape "$timed_out")" \
		"$(csv_escape "$peak_working_set_mb")" \
		"$(csv_escape "$fallback_warnings")" \
		"$(csv_escape "$shutdown_graceful")" \
		"$(csv_escape "$run_directory")" >>"$csv_path"
fi
