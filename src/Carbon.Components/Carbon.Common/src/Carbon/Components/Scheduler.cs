namespace Carbon.Components;

/// <summary>
/// Main-thread dispatcher. Runs queued callbacks on the next frame and delayed ones later on.
/// Thread-safe, so worker threads can use it to get back onto the main thread.
/// </summary>
public class Scheduler : FacepunchBehaviour
{
	private List<Action> _current = new();
	private List<Action> _previous = new();
	private readonly object _lock = new();

	/// <summary>Fired every LateUpdate, after the frame queue ran.</summary>
	public event Action OnLateUpdate;

	/// <summary>Queues <paramref name="callback"/> for the next frame.</summary>
	public void NextFrame(Action callback)
	{
		if (callback == null)
		{
			return;
		}

		lock (_lock)
		{
			_current.Add(callback);
		}
	}

	public void Update()
	{
		if (_current.Count == 0)
		{
			return;
		}

		List<Action> queue;
		lock (_lock)
		{
			queue = _current;
			_current = _previous;
			_previous = queue;
		}

		for (var i = 0; i < queue.Count; i++)
		{
			try
			{
				queue[i]();
			}
			catch (Exception exception)
			{
				Logger.Error("Failed to execute next-frame callback", exception.InnerException ?? exception);
			}
		}

		queue.Clear();
	}

	/// <summary>Runs <paramref name="callback"/> once after the delay.</summary>
	public Delay In(float seconds, Action callback)
	{
		return new Delay(this, seconds, callback, repeat: false);
	}

	/// <summary>Runs <paramref name="callback"/> repeatedly until the returned handle is destroyed.</summary>
	public Delay Every(float seconds, Action callback)
	{
		return new Delay(this, seconds, callback, repeat: true);
	}

	public void LateUpdate()
	{
		try
		{
			OnLateUpdate?.Invoke();
		}
		catch (Exception exception)
		{
			Logger.Error("Failed to execute late-update callback", exception);
		}
	}

	/// <summary>Handle of a delayed callback.</summary>
	public sealed class Delay
	{
		private readonly Scheduler _scheduler;
		private readonly Action _callback;
		private readonly bool _repeat;

		public bool Destroyed { get; private set; }

		internal Delay(Scheduler scheduler, float seconds, Action callback, bool repeat)
		{
			_scheduler = scheduler;
			_callback = callback;
			_repeat = repeat;

			if (repeat)
			{
				scheduler.InvokeRepeating(Run, seconds, seconds);
			}
			else
			{
				scheduler.Invoke(Run, seconds);
			}
		}

		public void Destroy()
		{
			if (Destroyed)
			{
				return;
			}

			Destroyed = true;
			_scheduler.CancelInvoke(Run);
		}

		private void Run()
		{
			if (Destroyed)
			{
				return;
			}

			if (!_repeat)
			{
				Destroyed = true;
			}

			try
			{
				_callback?.Invoke();
			}
			catch (Exception exception)
			{
				Logger.Error("Failed to execute delayed callback", exception);
			}
		}
	}
}
