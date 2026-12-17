#if FERRITE
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;

/*
 *
 * Copyright (c) 2026 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Profiler;

/// <summary>
/// Entry and exit probes that <see cref="FerriteInstrumenter"/> weaves into every method of a profiled assembly.
/// They do nothing but read a flag while no recording runs.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FerriteProbe
{
	public static void Enter(int method)
	{
		if (!FerriteRecorder.Recording)
		{
			return;
		}

		FerriteRecorder.Current.Enter(method);
	}

	public static void Exit(int method, bool completed)
	{
		if (!FerriteRecorder.Recording)
		{
			return;
		}

		FerriteRecorder.Current.Exit(method, !completed);
	}
}

/// <summary>
/// Results of one method over a recording, as CarbonNative's <c>MethodResult</c>.
/// </summary>
internal struct FerriteMethodResult
{
	public ulong Calls;
	public ulong TotalAllocations;
	public ulong OwnAllocations;
	public ulong TotalExceptions;
	public ulong OwnExceptions;
	public long TotalTicks;
	public long OwnTicks;

	public readonly bool IsEmpty => Calls == 0 && TotalAllocations == 0 && OwnAllocations == 0 && TotalExceptions == 0 && OwnExceptions == 0 && TotalTicks == 0 && OwnTicks == 0;

	public void MergeFrom(in FerriteMethodResult other)
	{
		Calls += other.Calls;
		TotalAllocations += other.TotalAllocations;
		OwnAllocations += other.OwnAllocations;
		TotalExceptions += other.TotalExceptions;
		OwnExceptions += other.OwnExceptions;
		TotalTicks += other.TotalTicks;
		OwnTicks += other.OwnTicks;
	}
}

/// <summary>
/// The call stack of one thread, a port of CarbonNative's <c>CallRecorder</c> (recording.rs).
/// Allocations come from the thread's allocation counter rather than per-object callbacks.
/// </summary>
internal sealed class FerriteRecorder
{
	internal static volatile bool Recording;
	internal static volatile bool Timings;
	internal static volatile bool Allocations;
	internal static int MainThread = -1;

	private static readonly List<FerriteRecorder> _all = new();

	[ThreadStatic]
	private static FerriteRecorder _current;

	internal static FerriteRecorder Current => _current ?? Register();

	private struct Frame
	{
		public int Method;
		public int Entry;
		public bool Timed;
		public bool Counted;
		public long Started;
		public long Children;
		public long AllocationsAtStart;
		public long ChildAllocations;
	}

	private struct Entry
	{
		public int Method;
		public int ActiveFrames;
		public FerriteMethodResult Result;
	}

	private readonly Thread _thread = Thread.CurrentThread;
	private readonly bool _main = Environment.CurrentManagedThreadId == MainThread;
	private readonly Dictionary<int, int> _entryIndex = new();
	private Frame[] _stack = new Frame[64];
	private Entry[] _entries = new Entry[64];
	private int _depth;
	private int _entryCount;
	private int _busy;

	private static FerriteRecorder Register()
	{
		var recorder = new FerriteRecorder();

		lock (_all)
		{
			_all.Add(recorder);
		}

		return _current = recorder;
	}

	// Pairs with Stop: either this thread sees Recording == false, or Stop sees _busy == 1 and waits
	private bool Acquire()
	{
		Interlocked.Exchange(ref _busy, 1);

		if (Recording)
		{
			return true;
		}

		Volatile.Write(ref _busy, 0);
		return false;
	}

	private void Release()
	{
		Volatile.Write(ref _busy, 0);
	}

	private int GetEntry(int method)
	{
		if (_entryIndex.TryGetValue(method, out var index))
		{
			return index;
		}

		if (_entryCount == _entries.Length)
		{
			Array.Resize(ref _entries, _entries.Length * 2);
		}

		index = _entryCount++;
		_entries[index] = new Entry { Method = method };
		_entryIndex[method] = index;
		return index;
	}

	internal void Enter(int method)
	{
		if (!Acquire())
		{
			return;
		}

		var entry = GetEntry(method);
		_entries[entry].ActiveFrames++;

		if (_depth == _stack.Length)
		{
			Array.Resize(ref _stack, _stack.Length * 2);
		}

		ref var frame = ref _stack[_depth++];
		frame.Method = method;
		frame.Entry = entry;
		frame.Children = 0;
		frame.ChildAllocations = 0;
		frame.Counted = Allocations;
		frame.AllocationsAtStart = frame.Counted ? GC.GetAllocatedBytesForCurrentThread() : 0;

		// Only the main thread is timed, as on Mono; read the clock last so the probe's own work is left out
		frame.Timed = Timings && _main;
		frame.Started = frame.Timed ? Stopwatch.GetTimestamp() : 0;

		Release();
	}

	internal void Exit(int method, bool exceptional)
	{
		var now = Stopwatch.GetTimestamp();

		if (!Acquire())
		{
			return;
		}

		var index = -1;

		for (var i = _depth - 1; i >= 0; i--)
		{
			if (_stack[i].Method == method)
			{
				index = i;
				break;
			}
		}

		// An exit without its entry: the call started before the recording did
		if (index < 0)
		{
			Release();
			return;
		}

		// Frames above it missed their exits
		for (var i = index + 1; i < _depth; i++)
		{
			_entries[_stack[i].Entry].ActiveFrames--;
		}

		_depth = index;
		var frame = _stack[index];
		ref var entry = ref _entries[frame.Entry];

		var totalTime = frame.Timed ? now - frame.Started : 0L;
		var totalAllocations = frame.Counted ? Math.Max(GC.GetAllocatedBytesForCurrentThread() - frame.AllocationsAtStart, 0L) : 0L;

		entry.ActiveFrames--;
		entry.Result.Calls++;
		entry.Result.OwnAllocations += (ulong)Math.Max(totalAllocations - frame.ChildAllocations, 0L);

		if (exceptional)
		{
			entry.Result.TotalExceptions++;
		}

		if (frame.Timed)
		{
			entry.Result.OwnTicks += Math.Max(totalTime - frame.Children, 0L);
		}

		// Recursive calls count once towards totals: only the outermost frame adds them
		if (entry.ActiveFrames == 0)
		{
			entry.Result.TotalAllocations += (ulong)totalAllocations;
			entry.Result.TotalTicks += totalTime;
		}

		if (_depth > 0)
		{
			ref var parent = ref _stack[_depth - 1];
			parent.ChildAllocations += totalAllocations;

			if (parent.Timed && frame.Timed)
			{
				parent.Children += totalTime;
			}
		}

		Release();
	}

	internal void ExceptionThrown()
	{
		if (!Acquire())
		{
			return;
		}

		if (_depth > 0)
		{
			_entries[_stack[_depth - 1].Entry].Result.OwnExceptions++;
		}

		Release();
	}

	private void WaitUntilIdle()
	{
		var spinner = new SpinWait();

		while (Volatile.Read(ref _busy) != 0)
		{
			spinner.SpinOnce();
		}
	}

	private void Collect(Dictionary<int, FerriteMethodResult> report, bool keepStacks)
	{
		for (var i = 0; i < _entryCount; i++)
		{
			ref var entry = ref _entries[i];

			if (entry.Result.IsEmpty)
			{
				continue;
			}

			report.TryGetValue(entry.Method, out var result);
			result.MergeFrom(entry.Result);
			report[entry.Method] = result;
			entry.Result = default;
		}

		if (!keepStacks)
		{
			Clear();
		}
	}

	private void Clear()
	{
		_depth = 0;
		_entryCount = 0;
		_entryIndex.Clear();
	}

	/// <summary>
	/// Starts recording. Main thread only.
	/// </summary>
	internal static void Start(bool timings, bool allocations, bool keepStacks)
	{
		MainThread = Environment.CurrentManagedThreadId;
		Timings = timings;
		Allocations = allocations;

		lock (_all)
		{
			if (!keepStacks)
			{
				foreach (var recorder in _all)
				{
					recorder.Clear();
				}
			}
		}

		Recording = true;
		Interlocked.MemoryBarrier();
	}

	/// <summary>
	/// Stops recording and collects the results of every thread. Main thread only.
	/// </summary>
	internal static void Stop(Dictionary<int, FerriteMethodResult> report, bool keepStacks)
	{
		Recording = false;
		Interlocked.MemoryBarrier();

		lock (_all)
		{
			foreach (var recorder in _all)
			{
				recorder.WaitUntilIdle();
			}

			for (var i = _all.Count - 1; i >= 0; i--)
			{
				var recorder = _all[i];

				if (report != null)
				{
					recorder.Collect(report, keepStacks);
				}
				else if (!keepStacks)
				{
					recorder.Clear();
				}

				if (!recorder._thread.IsAlive)
				{
					_all.RemoveAt(i);
				}
			}
		}
	}
}
#endif
