namespace Carbon;

/// <summary>
/// Runs work away from the server's frame, on at most a few threads that the game goes before. Work starts in the order it came in.
/// Work on it must not wait for other work on the same queue, continue with that instead.
/// </summary>
internal sealed class WorkQueue(string name, int maxThreads, int maxWaiting) : TaskScheduler
{
	private const int IdleMs = 10_000;

	/// <summary>Code can be nested deeply, and every level takes some of it.</summary>
	private const int StackSize = 64 * 1024 * 1024;

	private readonly Queue<Task> _waiting = new();
	private int _threads;
	private int _idle;

	public override int MaximumConcurrencyLevel => maxThreads;

	/// <summary>If too much is waiting already to take in more.</summary>
	public bool IsFull
	{
		get
		{
			lock (_waiting)
			{
				return _waiting.Count >= maxWaiting;
			}
		}
	}

	public Task<T> Run<T>(Func<T> run)
	{
		return Task.Factory.StartNew(run, CancellationToken.None, TaskCreationOptions.DenyChildAttach, this);
	}

	protected override void QueueTask(Task task)
	{
		lock (_waiting)
		{
			_waiting.Enqueue(task);
			if (_waiting.Count <= _idle)
			{
				Monitor.Pulse(_waiting);
				return;
			}
			if (_threads >= maxThreads)
			{
				return;
			}
			_threads++;
		}
		new System.Threading.Thread(Work, StackSize)
		{
			IsBackground = true,
			Name = name,
			Priority = System.Threading.ThreadPriority.BelowNormal
		}.Start();
	}

	protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued)
	{
		return false;
	}

	protected override IEnumerable<Task> GetScheduledTasks()
	{
		lock (_waiting)
		{
			return _waiting.ToArray();
		}
	}

	/// <summary>A task can end its thread, by running out of stack for example. The others go on with a new one then.</summary>
	private void Work()
	{
		var isDone = false;
		try
		{
			WorkUntilIdle();
			isDone = true;
		}
		finally
		{
			if (!isDone)
			{
				lock (_waiting)
				{
					_threads--;
				}
			}
		}
	}

	private void WorkUntilIdle()
	{
		while (true)
		{
			Task task;
			lock (_waiting)
			{
				if (_waiting.Count == 0)
				{
					_idle++;
					Monitor.Wait(_waiting, IdleMs);
					_idle--;
				}
				if (_waiting.Count == 0)
				{
					_threads--;
					return;
				}
				task = _waiting.Dequeue();
			}
			TryExecuteTask(task);
		}
	}
}
