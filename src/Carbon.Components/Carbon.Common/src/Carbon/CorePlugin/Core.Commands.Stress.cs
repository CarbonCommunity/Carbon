namespace Carbon.Core;

#pragma warning disable IDE0051

public partial class CorePlugin
{
	private const string StressSyntax = "Syntax: c.stress.start <light|medium|heavy> [seconds=60, 0=until stopped] [-profile] [-force], or c.stress.start custom <seconds> <players> <npcs> <hits> <spawns> <snapshots> <ticks> <loots> [-profile] [-force]";

	[ConsoleCommand("stress.start", "Simulates load (fake players sending movement and looting, NPCs, damage, entity spawns, serialization) and compares frame times before and under it. Lags the server: not for live ones. " + StressSyntax)]
	[AuthLevel(2)]
	private void StressStart(ConsoleSystem.Arg arg)
	{
		var preset = arg.GetString(0);
		var seconds = Mathf.Clamp(arg.GetFloat(1, 60f), 0f, 3600f);

		if (preset == "custom" && arg.HasArgs(9))
		{
			Start(new StressTest.Load
			{
				Players = arg.GetInt(2),
				Npcs = arg.GetInt(3),
				Hits = arg.GetInt(4),
				Spawns = arg.GetInt(5),
				Snapshots = arg.GetInt(6),
				Ticks = arg.GetInt(7),
				Loots = arg.GetInt(8)
			});
			return;
		}

		if (!StressTest.Load.TryGetPreset(preset, out var load))
		{
			arg.ReplyWith(StressSyntax);
			return;
		}

		Start(load);

		void Start(StressTest.Load value)
		{
			var error = StressTest.Start(value, seconds, arg.HasArg("-force"), arg.HasArg("-profile"));

			arg.ReplyWith(error == null
				? $"Measuring the server as it is, then loading it with {value}. {(seconds > 0 ? "The result is logged once it's done" : "It runs until c.stress.stop")}"
				: $"Couldn't start: {error}");
		}
	}

	[ConsoleCommand("stress.stop", "Ends the stress test and removes everything it spawned.")]
	[AuthLevel(2)]
	private void StressStop(ConsoleSystem.Arg arg)
	{
		arg.ReplyWith(StressTest.Stop() ? "Ending the stress test" : "No stress test is running");
	}

	[ConsoleCommand("stress.status", "What the stress test is doing.")]
	[AuthLevel(2)]
	private void StressStatus(ConsoleSystem.Arg arg)
	{
		arg.ReplyWith(StressTest.GetStatus());
	}

	[ConsoleCommand("stress.measure", "Measures frame times, with or without a stress test running. Syntax: c.stress.measure [seconds=10] [label]")]
	[AuthLevel(2)]
	private void StressMeasure(ConsoleSystem.Arg arg)
	{
		var seconds = Mathf.Clamp(arg.GetFloat(0, 10f), 1f, 600f);
		var label = arg.GetString(1, "Frame times");
		var error = StressTest.Measure(seconds, stats => Logger.Log($"{label}: {stats}"));
		arg.ReplyWith(error == null ? $"Measuring for {seconds:0}s" : $"Couldn't measure: {error}");
	}
}
