#if FERRITE
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Carbon.Profiler;
using Facepunch;

/*
 *
 * Copyright (c) 2026 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Components;

/// <summary>
/// The Ferrite (.NET) backend of the profiler. .NET has no in-process equivalent of Mono's profiler API, so:
/// <list type="bullet">
/// <item>calls, timings, exceptions and call allocations come from probes <see cref="FerriteInstrumenter"/> weaves into
/// profiled assemblies as they load, recorded per thread by <see cref="FerriteRecorder"/>, with the thread's allocation counter
/// standing in for the allocation callback;</item>
/// <item>allocations per type come from the runtime's allocation samples, read through an in-process EventPipe session
/// (<see cref="FerriteAllocationListener"/>), so they are estimates;</item>
/// <item>GC pauses come from the GC's own pause counters.</item>
/// </list>
/// As on Mono, an assembly is only profiled when it loads while it's tracked: tracking one that is loaded needs it reloaded.
/// Assemblies on disk (Assembly-CSharp and the like) load before Carbon does and can't be profiled.
/// </summary>
public static unsafe partial class MonoProfiler
{
	private static readonly ConcurrentDictionary<Guid, FerriteAssembly> _instrumented = new();
	private static readonly ConcurrentDictionary<ModuleHandle, FerriteAssembly> _boundAssemblies = new();

	private static ProfilerArgs _sessionArgs;
	private static long _sessionStarted;
	private static int _gcCountAtStart;
	private static TimeSpan _gcPauseAtStart;
	private static bool _exceptionHandlerInstalled;

	private static readonly long[] _scopeStart = new long[MaxAllocationScopes];
	private static readonly long[] _scopeNested = new long[MaxAllocationScopes];

	/// <summary>
	/// Starts the profiler if it is not running yet: assemblies that load from now on while tracked get probes.
	/// </summary>
	public static bool Start()
	{
		if (Crashed)
		{
			return false;
		}

		if (!Enabled)
		{
			Enabled = true;
			Engine.Debug.LogWarning("[MonoProfiler] Started. Plugins loaded before now are only profiled after they are reloaded.");
		}

		return true;
	}

	/// <summary>
	/// Weaves probes into an assembly about to load when it's tracked; returns <paramref name="raw"/> otherwise.
	/// Call <see cref="TryStartProfileFor"/> once it loaded.
	/// </summary>
	public static byte[] Instrument(MonoProfilerConfig.ProfileTypes profileType, string value, byte[] raw)
	{
		var config = MonoProfilerConfig.Instance;

		if (raw == null || config == null || !config.TrackCalls || !config.IsWhitelisted(profileType, value))
		{
			return raw;
		}

		if (!Enabled && (!config.Enabled || !Start()))
		{
			return raw;
		}

		try
		{
			var timer = Stopwatch.StartNew();
			var result = FerriteInstrumenter.Instrument(raw, value, out var assembly, out var instrumented, out var skipped);
			_instrumented[assembly.Mvid] = assembly;

			Engine.Debug.Log($"[MonoProfiler] Instrumented {profileType} '{value}': {instrumented:n0} methods" +
			                 $"{(skipped > 0 ? $" ({skipped:n0} skipped)" : string.Empty)} in {timer.Elapsed.TotalMilliseconds:0}ms");
			return result;
		}
		catch (Exception ex)
		{
			Engine.Debug.LogError($"[MonoProfiler] Couldn't instrument {profileType} '{value}', loading it without profiling: {ex}");
			return raw;
		}
	}

	/// <summary>
	/// The image an assembly was loaded from, before it got probes.
	/// </summary>
	public static byte[] GetAssemblyImage(ModuleHandle handle)
	{
		return _boundAssemblies.TryGetValue(handle, out var assembly) ? assembly.Image : null;
	}

	/// <summary>
	/// The metadata token of a method in <see cref="CallRecord.method_handle"/>.
	/// </summary>
	public static uint GetMethodToken(MonoMethod* handle)
	{
		return FerriteInstrumenter.GetMethod((int)(nint)handle)?.Token ?? 0;
	}

	public static bool ProfileAssembly(Assembly assembly, string assemblyName, bool incremental, MonoProfilerConfig.ProfileTypes profileType)
	{
		if (!Enabled || assembly == null || !_instrumented.TryGetValue(assembly.ManifestModule.ModuleVersionId, out var instrumented))
		{
			return false;
		}

		var incrementedValue = incremental ? AssemblyBank.Increment(assemblyName) : assemblyName;
		var handle = assembly.ManifestModule.ModuleHandle;

		instrumented.Handle = handle;
		instrumented.IsBound = true;
		_boundAssemblies[handle] = instrumented;

		AssemblyMap[handle] = new AssemblyNameEntry
		{
			name = assembly.GetName().Name,
			displayName = incrementedValue,
			displayNameNonIncrement = assemblyName,
			profileType = profileType
		};

		return true;
	}

	/// <summary>
	/// Opens a scope that counts the bytes the main thread allocates until <see cref="EndAllocationScope"/>.
	/// Scopes nest: an allocation is counted by the innermost open scope only, and neither collections
	/// nor other threads change the count. Must be called on the main thread.
	/// </summary>
	/// <returns>False when no scope was opened: don't call <see cref="EndAllocationScope"/> then.</returns>
	public static bool BeginAllocationScope()
	{
		// A scope nested deeper than the stack counts nothing: its allocations stay with the deepest counted scope
		if (_allocationScopes < MaxAllocationScopes)
		{
			_scopeStart[_allocationScopes] = GC.GetAllocatedBytesForCurrentThread();
			_scopeNested[_allocationScopes] = 0;
		}

		_allocationScopes++;
		return true;
	}

	/// <summary>
	/// Closes the scope opened by the last <see cref="BeginAllocationScope"/> that returned true.
	/// </summary>
	/// <returns>The bytes allocated inside the scope, without those counted by scopes nested in it.</returns>
	public static long EndAllocationScope()
	{
		if (_allocationScopes <= 0)
		{
			return 0L;
		}

		if (_allocationScopes-- > MaxAllocationScopes)
		{
			return 0L;
		}

		var index = _allocationScopes;
		var total = Math.Max(GC.GetAllocatedBytesForCurrentThread() - _scopeStart[index], 0L);

		if (index > 0)
		{
			_scopeNested[index - 1] += total;
		}

		return Math.Max(total - _scopeNested[index], 0L);
	}

	private static void OnRecordingStopped()
	{
		CancelTimers();
		RecordingStopped?.Invoke();
	}

	private static void OnFirstChanceException(object sender, FirstChanceExceptionEventArgs args)
	{
		if (FerriteRecorder.Recording)
		{
			FerriteRecorder.Current.ExceptionThrown();
		}
	}

	public static bool? ToggleProfiling(ProfilerArgs args = AllFlags, bool logging = true)
	{
		if (!Start())
		{
			Engine.Debug.Log("Profiler disabled");
			return null;
		}

		AssemblyRecords.Clear();
		CallRecords.Clear();
		MemoryRecords.Clear();

		return IsRecording ? StopSession(args, logging) : StartSession(args, logging);
	}

	private static bool? StartSession(ProfilerArgs args, bool logging)
	{
		if (args.HasFlag(ProfilerArgs.Abort))
		{
			if (logging)
			{
				Engine.Debug.LogWarning("[MonoProfiler] Profiler aborted");
			}

			return false;
		}

		var calls = args.HasFlag(ProfilerArgs.Calls) && (MonoProfilerConfig.Instance?.TrackCalls ?? true);
		var callMemory = calls && args.HasFlag(ProfilerArgs.CallMemory);
		var advancedMemory = args.HasFlag(ProfilerArgs.AdvancedMemory);
		var gcEvents = args.HasFlag(ProfilerArgs.GCEvents);

		if (!calls && !callMemory && !advancedMemory && !gcEvents)
		{
			Engine.Debug.LogError("[MonoProfiler] Failed to toggle profiler: InvalidArgs");
			return null;
		}

		// Stacks carry over between FastResume recordings only
		var keepStacks = args.HasFlag(ProfilerArgs.FastResume) && _sessionArgs.HasFlag(ProfilerArgs.FastResume);
		_sessionArgs = args;

		if (advancedMemory)
		{
			try
			{
				FerriteAllocationListener.Begin();
			}
			catch (Exception ex)
			{
				Engine.Debug.LogError($"[MonoProfiler] Couldn't start the allocation listener: {ex.Message}");
			}
		}

		if (calls && !_exceptionHandlerInstalled)
		{
			AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
			_exceptionHandlerInstalled = true;
		}

		_gcCountAtStart = GC.CollectionCount(0);
		_gcPauseAtStart = GC.GetTotalPauseDuration();
		_sessionStarted = Stopwatch.GetTimestamp();

		if (calls)
		{
			FerriteRecorder.Start(args.HasFlag(ProfilerArgs.Timings), callMemory, keepStacks);
		}

		CallRecords.Disabled = !calls;
		IsRecording = true;

		if (logging)
		{
			Engine.Debug.LogWarning($"[MonoProfiler] Started recording..");
		}

		_durationTimer = Pool.Get<Stopwatch>();
		_durationTimer.Reset();
		_durationTimer.Start();
		return true;
	}

	private static bool? StopSession(ProfilerArgs args, bool logging)
	{
		var sessionTicks = Stopwatch.GetTimestamp() - _sessionStarted;
		var sessionArgs = _sessionArgs;
		var keepStacks = args.HasFlag(ProfilerArgs.FastResume) && !args.HasFlag(ProfilerArgs.Abort);
		var aborted = args.HasFlag(ProfilerArgs.Abort);

		_dataProcessTimer = Pool.Get<Stopwatch>();
		_dataProcessTimer.Reset();
		_dataProcessTimer.Start();

		var calls = aborted ? null : Pool.Get<Dictionary<int, FerriteMethodResult>>();
		calls?.Clear();
		FerriteRecorder.Stop(calls, keepStacks);

		if (!keepStacks && _exceptionHandlerInstalled)
		{
			AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
			_exceptionHandlerInstalled = false;
		}

		var types = aborted ? null : FerriteAllocationListener.End();

		if (aborted)
		{
			FerriteAllocationListener.Abort();
			_sessionArgs = ProfilerArgs.None;
			IsRecording = false;

			if (logging)
			{
				Engine.Debug.LogWarning("[MonoProfiler] Profiler aborted");
			}

			Pool.FreeUnmanaged(ref _dataProcessTimer);
			Pool.FreeUnmanaged(ref _durationTimer);
			OnRecordingStopped();
			return false;
		}

		if (!keepStacks)
		{
			_sessionArgs = ProfilerArgs.None;
		}

		var totalTime = TicksToMicroseconds(sessionTicks);

		if (calls != null)
		{
			BuildCallRecords(calls, totalTime);
			Pool.FreeUnmanaged(ref calls);
		}

		if (types != null)
		{
			BuildMemoryRecords(types);
		}

		if (sessionArgs.HasFlag(ProfilerArgs.AdvancedMemory) && MemoryRecords.Count == 0 && logging)
		{
			Engine.Debug.LogWarning($"[MonoProfiler] No allocations by type were recorded: {FerriteAllocationListener.Status}");
		}

		GCStats = sessionArgs.HasFlag(ProfilerArgs.GCEvents)
			? new GCRecord
			{
				calls = (ulong)Math.Max(GC.CollectionCount(0) - _gcCountAtStart, 0),
				total_time = (ulong)Math.Max((GC.GetTotalPauseDuration() - _gcPauseAtStart).Ticks / (TimeSpan.TicksPerMillisecond / 1000), 0L)
			}
			: default;

		CallRecords.Disabled = CallRecords.Count == 0;
		IsRecording = false;

		DataProcessingTime = _dataProcessTimer.Elapsed;
		Pool.FreeUnmanaged(ref _dataProcessTimer);

		if (logging)
		{
			Engine.Debug.LogWarning($"[MonoProfiler] Recording ended");
		}

		DurationTime = _durationTimer.Elapsed;
		Pool.FreeUnmanaged(ref _durationTimer);
		OnRecordingStopped();
		return false;
	}

	private static ulong TicksToMicroseconds(long ticks)
	{
		return ticks <= 0 ? 0UL : (ulong)(ticks * (1_000_000d / Stopwatch.Frequency));
	}

	private static double PercentageOf(ulong part, ulong total)
	{
		return total == 0 ? 0d : part / (double)total * 100d;
	}

	private static void BuildCallRecords(Dictionary<int, FerriteMethodResult> results, ulong totalTime)
	{
		var methods = Pool.Get<Dictionary<(ModuleHandle, string), CallRecord>>();
		var assemblies = Pool.Get<Dictionary<ModuleHandle, AssemblyRecord>>();
		methods.Clear();
		assemblies.Clear();

		foreach (var (id, result) in results)
		{
			var method = FerriteInstrumenter.GetMethod(id);

			if (method is not { Assembly.IsBound: true } || !AssemblyMap.TryGetValue(method.Assembly.Handle, out var assemblyName))
			{
				continue;
			}

			var handle = method.Assembly.Handle;
			var ownTime = TicksToMicroseconds(result.OwnTicks);

			// Overloads share a name and a record, as on Mono
			if (!methods.TryGetValue((handle, method.Name), out var record))
			{
				record = new CallRecord
				{
					assembly_handle = handle,
					method_handle = (MonoMethod*)(nint)id,
					assembly_name = assemblyName,
					method_name = method.Name
				};
			}

			record.total_time += TicksToMicroseconds(result.TotalTicks);
			record.own_time += ownTime;
			record.calls += result.Calls;
			record.total_alloc += result.TotalAllocations;
			record.own_alloc += result.OwnAllocations;
			record.total_exceptions += result.TotalExceptions;
			record.own_exceptions += result.OwnExceptions;
			methods[(handle, method.Name)] = record;

			assemblies.TryGetValue(handle, out var assembly);
			assembly.assembly_handle = handle;
			assembly.assembly_name = assemblyName;
			assembly.calls += result.Calls;
			assembly.alloc += result.OwnAllocations;
			assembly.total_time += ownTime;
			assembly.total_exceptions += result.OwnExceptions;
			assemblies[handle] = assembly;
		}

		foreach (var record in methods.Values)
		{
			var entry = record;
			entry.total_time_percentage = PercentageOf(entry.total_time, totalTime);
			entry.own_time_percentage = PercentageOf(entry.own_time, totalTime);
			CallRecords.Add(entry);
		}

		foreach (var record in assemblies.Values)
		{
			var entry = record;
			entry.total_time_percentage = PercentageOf(entry.total_time, totalTime);
			AssemblyRecords.Add(entry);
		}

		Pool.FreeUnmanaged(ref methods);
		Pool.FreeUnmanaged(ref assemblies);
	}

	private static void BuildMemoryRecords(Dictionary<IntPtr, FerriteTypeAllocations> types)
	{
		foreach (var type in types.Values)
		{
			var module = type.Type?.Module;

			if (module == null)
			{
				continue;
			}

			var handle = module.ModuleHandle;

			if (!AssemblyMap.TryGetValue(handle, out var assemblyName))
			{
				var name = module.Assembly.GetName().Name;
				AssemblyMap[handle] = assemblyName = new AssemblyNameEntry
				{
					name = name, displayName = name, displayNameNonIncrement = name, profileType = MonoProfilerConfig.ProfileTypes.Assembly
				};
			}

			// Not cached by id: a type id is reused once the plugin owning its type unloads
			var className = type.TypeName ?? type.Type.FullName;

			MemoryRecords.Add(new MemoryRecord
			{
				assembly_handle = handle,
				class_handle = type.TypeId,
				allocations = (ulong)Math.Round(type.Allocations),
				total_alloc_size = (ulong)Math.Round(type.Bytes),
				instance_size = type.Type.IsArray ? 0 : type.InstanceSize,
				class_token = (uint)type.Type.MetadataToken,
				assembly_name = assemblyName,
				class_name = className
			});
		}
	}
}
#endif
