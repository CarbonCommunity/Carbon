using System.Diagnostics;

namespace Carbon;

/// <summary>Tells when something on the main thread took as long as it may in one frame.</summary>
internal struct FrameBudget(double milliseconds)
{
	private readonly long _ticks = (long)(milliseconds * Stopwatch.Frequency / 1000);
	private long _started = Stopwatch.GetTimestamp();

	public readonly bool IsSpent => Stopwatch.GetTimestamp() - _started >= _ticks;

	/// <summary>For the next frame.</summary>
	public void Restart()
	{
		_started = Stopwatch.GetTimestamp();
	}
}
