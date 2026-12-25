using Facepunch.Math;

namespace Carbon;

public static partial class WebControlPanel
{
	/// <summary>Recordings can have hundreds of megabytes. One after the other, so the list only has those that are written.</summary>
	private static readonly WorkQueue profileFiles = new("Carbon.WebPanel.Profiles", 1, 100);

	private struct ProfileInfo
	{
		public string Path;
		public long Size;
		public int Time;
		public bool IsValid;
		public int Protocol;
		public float Duration;
		public bool IsCompared;
	}

	private static ProfileInfo[] FindProfiles()
	{
		var files = new DirectoryInfo(Defines.GetProfilesFolder()).GetFiles($"*.{MonoProfiler.ProfileExtension}");
		return [.. files.OrderByDescending(x => x.LastWriteTimeUtc).Select(file =>
		{
			var isValid = MonoProfiler.ValidateFile(file.FullName, out var protocol, out var duration, out var isCompared);
			return new ProfileInfo
			{
				Path = file.FullName,
				Size = file.Length,
				Time = Epoch.FromDateTime(file.LastWriteTimeUtc),
				IsValid = isValid,
				Protocol = protocol,
				Duration = (float)duration,
				IsCompared = isCompared
			};
		})];
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ProfilerView)]
	private static void RPC_ProfilesList(BridgeRead read)
	{
		if (profileFiles.IsFull)
		{
			return;
		}
		AnswerWhenDone(read, profileFiles.Run(FindProfiles), (write, profiles) =>
		{
			profiles ??= [];
			write.WriteObject(profiles.Length);
			foreach (var profile in profiles)
			{
				write.WriteObject(profile.Path);
				write.WriteObject(Path.GetFileNameWithoutExtension(profile.Path));
				write.WriteObject(profile.Size);
				write.WriteObject(profile.Time);
				write.WriteObject(profile.IsValid);
				write.WriteObject(profile.Protocol);
				write.WriteObject(profile.Duration);
				write.WriteObject(profile.IsCompared);
			}
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ProfilerLoad)]
	private static void RPC_ProfilesLoad(BridgeRead read)
	{
		if (FindProfile(read.String()) is not { } path || profileFiles.IsFull)
		{
			return;
		}

		AnswerWhenDone(read, profileFiles.Run(() => File.ReadAllBytes(path)), (write, profile) =>
		{
			write.WriteObject(Path.GetFileName(path));
			WriteBlob(write, profile);
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ProfilerEdit)]
	private static void RPC_ProfilesDelete(BridgeRead read)
	{
		if (FindProfile(read.String()) is not { } path)
		{
			return;
		}

		RunProfiles(() => File.Delete(path));
	}

	/// <summary>Null for anything but a recording. Looks at the folder first, as only asking for a file on another machine signs in there.</summary>
	private static string FindProfile(string path)
	{
		path = Path.GetFullPath(path);
		return Path.GetDirectoryName(path) == Defines.GetProfilesFolder() && Path.GetExtension(path) == $".{MonoProfiler.ProfileExtension}" && File.Exists(path) ? path : null;
	}

	/// <summary>For changes that get no answer.</summary>
	private static void RunProfiles(Action run)
	{
		profileFiles.Run(() =>
		{
			try
			{
				run();
			}
			catch (Exception ex)
			{
				Logger.Error("Failed to work with the recordings of the profiler in the Control Panel", ex);
			}
			return true;
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ProfilerView)]
	private static void RPC_ProfilesState(BridgeRead read)
	{
		var write = StartRpcResponse();
		write.WriteObject(MonoProfiler.IsRecording);
		write.WriteObject(MonoProfiler.Enabled);
		write.WriteObject(MonoProfiler.Crashed);
		write.WriteObject((float)MonoProfiler.CurrentDurationTime.TotalSeconds);
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ProfilerEdit)]
	private static void RPC_ProfilesToggle(BridgeRead read)
	{
		var wantsCancel = read.Bool();
		var flags = MonoProfiler.ProfilerArgs.None;

		var callMemory = read.Bool();
		var advancedMemory = read.Bool();
		var timings = read.Bool();
		var calls = read.Bool();
		var gcEvents = read.Bool();
		var stackWalkAllocsEvents = read.Bool();

		if (callMemory) flags |= MonoProfiler.ProfilerArgs.CallMemory;
		if (advancedMemory) flags |= MonoProfiler.ProfilerArgs.AdvancedMemory;
		if (timings) flags |= MonoProfiler.ProfilerArgs.Timings;
		if (calls) flags |= MonoProfiler.ProfilerArgs.Calls;
		if (gcEvents) flags |= MonoProfiler.ProfilerArgs.GCEvents;
		if (stackWalkAllocsEvents) flags |= MonoProfiler.ProfilerArgs.StackWalkAllocations;

		if (flags == MonoProfiler.ProfilerArgs.None) flags = MonoProfiler.AllFlags;

		Community.Runtime.Core.NextFrame(() =>
		{
			if (MonoProfiler.IsRecording)
			{
				if (wantsCancel)
				{
					MonoProfiler.ToggleProfiling(MonoProfiler.ProfilerArgs.Abort, logging: false);
				}
				else
				{
					var sample = MonoProfiler.Sample.Create();
					MonoProfiler.ToggleProfiling(logging: false);
					sample.Resample();
					var date = DateTime.Now;
					var file = Path.Combine(Defines.GetProfilesFolder(), $"profile-{date.Year}_{date.Month:00}_{date.Day:00}_{date.Hour:00}{date.Minute:00}{date.Second:00}.{MonoProfiler.ProfileExtension}");
					MonoProfiler.Clear();
					RunProfiles(() => File.WriteAllBytes(file, sample.ToProto()));
				}
			}
			else
			{
				MonoProfiler.ToggleProfiling(flags, logging: false);
			}
		});
	}
}
