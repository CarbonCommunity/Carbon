using System.Diagnostics;

namespace Carbon.Jobs;

/// <summary>Its threads end when nothing is left, because the stack of a waiting one can keep its last compile in memory.</summary>
internal static class CompilerThreads
{
	// Deeply nested plugin code overflows the default stack of a thread
	private const int StackSize = 16 * 1024 * 1024;
	private const int StopMilliseconds = 5000;

	private static readonly int MaxThreads = Math.Min(Environment.ProcessorCount, 4);
	private static readonly Queue<Action<CancellationToken>> Jobs = new();
	private static CancellationTokenSource _stop = new();
	private static int _threads;

	public static int Finished { get; private set; }

	public static void Queue(Action<CancellationToken> job)
	{
		lock (Jobs)
		{
			Jobs.Enqueue(job);

			if (_threads >= MaxThreads)
			{
				return;
			}

			_threads++;
		}

		new Thread(Work, StackSize) { IsBackground = true, Name = "Carbon compiler" }.Start();
	}

	/// <summary>Waits for what is running, because the runtime it uses goes away.</summary>
	public static void Stop()
	{
		CancellationTokenSource stop;

		lock (Jobs)
		{
			Jobs.Clear();
			stop = _stop;
			_stop = new CancellationTokenSource();
		}

		stop.Cancel();

		lock (Jobs)
		{
			var time = Stopwatch.StartNew();

			while (_threads > 0 && time.ElapsedMilliseconds < StopMilliseconds)
			{
				Monitor.Wait(Jobs, 100);
			}
		}
	}

	private static void Work()
	{
		while (true)
		{
			Action<CancellationToken> job;
			CancellationToken stop;

			lock (Jobs)
			{
				if (Jobs.Count == 0)
				{
					_threads--;
					Monitor.PulseAll(Jobs);
					return;
				}

				job = Jobs.Dequeue();
				stop = _stop.Token;
			}

			try
			{
				job(stop);
			}
			catch (Exception ex)
			{
				Logger.Error("Failed compiling a plugin", ex);
			}

			lock (Jobs)
			{
				Finished++;
			}
		}
	}
}
