#if FERRITE
using Ferrite.Host;

namespace Carbon.Core;

#pragma warning disable IDE0051

public partial class CorePlugin
{
	private static string DebugNote => FerriteProfiler.SkipsCarbon
		? ". This is a Debug build of Carbon, which the profiler skips: use a Release one to see Carbon itself"
		: string.Empty;

	[ConsoleCommand("profile.capture", "Records every call for a few frames with Ferrite's method profiler and exports them for ui.perfetto.dev. Syntax: c.profile.capture [plugins|carbon|all|<filter>] [frames=30]")]
	[AuthLevel(2)]
	private void ProfileCapture(ConsoleSystem.Arg arg)
	{
		if (MonoProfiler.IsRecording)
		{
			arg.ReplyWith("Profiler is actively recording");
			return;
		}

		var frames = arg.GetInt(1, 30);
		var error = FerriteProfiler.Capture(arg.GetString(0, "carbon"), frames, OnFerriteCapture);

		arg.ReplyWith(error == null
			? $"Capturing {Math.Clamp(frames, 1, FerriteProfiler.MaxFrames)} frames; the result is logged once it's done{DebugNote}"
			: $"Couldn't capture: {error}");
	}

	[ConsoleCommand("profile.instrument", "Prepares methods for c.profile.capture ahead of time, so captures don't contain their compilation. Costs time on every call until c.profile.revert. Syntax: c.profile.instrument [plugins|carbon|all|<filter>]")]
	[AuthLevel(2)]
	private void ProfileInstrument(ConsoleSystem.Arg arg)
	{
		var error = FerriteProfiler.Instrument(arg.GetString(0, "carbon"));

		arg.ReplyWith(error == null
			? $"Instrumenting. Wait a minute, run c.profile.capture as often as needed, then c.profile.revert (happens by itself after {FerriteProfiler.RevertAfter / 60f:0} minutes){DebugNote}"
			: $"Couldn't instrument: {error}");
	}

	[ConsoleCommand("profile.revert", "Ends a capture of Ferrite's method profiler and takes it off every method.")]
	[AuthLevel(2)]
	private void ProfileRevert(ConsoleSystem.Arg arg)
	{
		var error = FerriteProfiler.Revert();
		arg.ReplyWith(error == null ? "Reverting the instrumented methods" : $"Couldn't revert: {error}");
	}

	[ConsoleCommand("profile.capturestatus", "The state of Ferrite's method profiler.")]
	[AuthLevel(2)]
	private void ProfileCaptureStatus(ConsoleSystem.Arg arg)
	{
		arg.ReplyWith(FerriteProfiler.GetStatus());
	}

	internal static void OnFerriteCapture(MethodCapture capture, string file)
	{
		FerriteProfiler.ToSample(capture, ref ProfileSample);

		if (ProfileSample.Assemblies.Count == 0)
		{
			Logger.Warn($"Captured {capture.Frames:n0} frames, but none of the picked methods ran. {FerriteProfiler.GetStatus()}");
			return;
		}

		var frames = Math.Max(capture.Frames, 1);
		var assemblies = ProfileSample.Assemblies.OrderByDescending(x => x.total_time).Take(15)
			.Select(x => $"  {x.total_time_ms / frames,8:0.000}ms {x.calls / (double)frames,10:n1} calls  {x.assembly_name.displayName}");

		Logger.Log($"Captured {capture.Frames:n0} frames in {capture.Seconds * 1000d:n1}ms. Own time and calls per frame, all threads:\n" +
		           $"{string.Join("\n", assemblies)}\nOpen '{file}' in https://ui.perfetto.dev");
	}
}
#endif
