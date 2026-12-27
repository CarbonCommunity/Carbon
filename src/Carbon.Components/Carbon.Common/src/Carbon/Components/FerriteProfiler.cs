#if FERRITE
using System.Diagnostics;
using System.Runtime.Loader;
using Carbon.Managers;
using Carbon.Profiler;
using Ferrite.Host;

/*
 *
 * Copyright (c) 2026 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Components;

/// <summary>
/// Drives the method profiler built into Ferrite, which times every call of the methods a filter picks: Rust, the engine,
/// Carbon, its libraries and plugins alike. The server has to start with the profiler's library loaded (<see cref="IsLoaded"/>).
/// It can't time collectible assemblies, so plugins load into contexts that never unload while it's loaded.
/// </summary>
public static class FerriteProfiler
{
	public const string PluginPrefix = "Script.";
	public const int MaxFrames = 1000;

	/// <summary>Instrumented methods cost time on every call, so they're reverted when nobody does it.</summary>
	public const float RevertAfter = 900f;

	private const float PollInterval = 0.25f;

	private static readonly Lazy<string> _whyNotLoaded = new(() =>
	{
		if (Environment.GetEnvironmentVariable("DOTNET_ENABLE_PROFILING") != "1")
		{
			return "the server didn't start with it (DOTNET_ENABLE_PROFILING, DOTNET_PROFILER and DOTNET_PROFILER_PATH: see docs/FERRITE.md)";
		}

		try
		{
			return MethodProfiler.TryBind(out var why) ? null : why ?? "its library couldn't be bound";
		}
		catch (Exception ex)
		{
			return ex.Message;
		}
	});

	private static Scheduler.Delay _watch;
	private static Scheduler.Delay _revert;
	private static bool _keepInstrumented;
	private static string _exportFile;

	/// <summary>Whether the server started with the profiler's library.</summary>
	public static bool IsLoaded => _whyNotLoaded.Value == null;

	public static string WhyNotLoaded => _whyNotLoaded.Value;

	public static bool IsBusy => _watch != null;

	/// <summary>Whether this is a build of Carbon the profiler leaves out: it skips assemblies built without optimisations.</summary>
	public static bool SkipsCarbon { get; } = typeof(FerriteProfiler).Assembly.GetCustomAttribute<DebuggableAttribute>() is { IsJITOptimizerDisabled: true };

	/// <summary>
	/// The filter of a scope: <c>plugins</c>, <c>carbon</c> (Carbon, plugins, extensions, modules and libraries), <c>all</c>
	/// (Ferrite's default filter), or globs over Assembly!Namespace.Type::Method as they are.
	/// </summary>
	public static string GetFilter(string scope)
	{
		const string plugins = $"{PluginPrefix}*!*";
		const string excludes = "!*::get_*;!*::set_*;!*::.ctor";

		switch (scope?.ToLowerInvariant())
		{
			case "plugins":
				return $"{plugins};{excludes}";

			case null or "" or "carbon":
				var names = AssemblyContexts.GetSharedNames().Where(x => !x.StartsWith("Carbon", StringComparison.OrdinalIgnoreCase));
				return string.Join(";", names.Select(x => $"{x}!*").Prepend(plugins).Prepend("Carbon*!*").Append(excludes));

			case "all":
				return string.Empty;

			default:
				return scope;
		}
	}

	/// <summary>
	/// Records <paramref name="frames"/> frames, exports them to the profiles folder and hands the totals to
	/// <paramref name="onDone"/>. Records what <see cref="Instrument"/> picked if it ran, <paramref name="scope"/> otherwise.
	/// </summary>
	/// <returns>Why it couldn't start, or null.</returns>
	public static string Capture(string scope, int frames, Action<MethodCapture, string> onDone)
	{
		if (GetProblem() is { } problem)
		{
			return problem;
		}

		var instrumented = MethodProfiler.Instrumentation == MethodProfiler.InstrumentationState.Instrumented;
		var options = new MethodCaptureOptions
		{
			Filter = instrumented ? string.Empty : GetFilter(scope),
			Frames = Math.Clamp(frames, 1, MaxFrames),
			TotalMegabytes = 256,
			ExportFolder = Defines.GetProfilesFolder(),
			ExportName = $"ferrite-{DateTime.Now:yyMMdd_HHmmss}"
		};

		var error = instrumented ? MethodProfiler.Capture(options) : MethodProfiler.Start(options);

		if (!string.IsNullOrEmpty(error))
		{
			return error;
		}

		_keepInstrumented = instrumented;
		_exportFile = Path.Combine(options.ExportFolder, MethodProfiler.ExportFileName(options.ExportName));
		_watch = Community.Runtime.Scheduler.Every(PollInterval, () => Poll(onDone));
		return null;
	}

	/// <summary>
	/// Rewrites the scope's methods without recording, so captures taken later don't contain their compilation.
	/// Plugins loaded afterwards aren't timed. Reverted by <see cref="Revert"/>, or by itself after <see cref="RevertAfter"/>.
	/// </summary>
	/// <returns>Why it couldn't start, or null.</returns>
	public static string Instrument(string scope)
	{
		if (GetProblem() is { } problem)
		{
			return problem;
		}

		var error = MethodProfiler.Instrument(new MethodCaptureOptions { Filter = GetFilter(scope) });

		if (!string.IsNullOrEmpty(error))
		{
			return error;
		}

		_revert?.Destroy();
		_revert = Community.Runtime.Scheduler.Every(RevertAfter, () =>
		{
			if (IsBusy)
			{
				return;
			}

			Logger.Warn("Reverting the methods instrumented for profiling: they've been so for too long");
			Revert();
		});
		return null;
	}

	/// <summary>
	/// Ends a capture if one runs, and takes the profiler off every method.
	/// </summary>
	/// <returns>Why it couldn't, or null.</returns>
	public static string Revert()
	{
		if (!IsLoaded)
		{
			return WhyNotLoaded;
		}

		_watch?.Destroy();
		_watch = null;
		_revert?.Destroy();
		_revert = null;

		var error = MethodProfiler.Stop();
		return string.IsNullOrEmpty(error) ? null : error;
	}

	public static string GetStatus()
	{
		return IsLoaded
			? $"{MethodProfiler.State}, methods {MethodProfiler.Instrumentation}, {MethodProfiler.AssembliesLoadedSince:n0} assemblies loaded since. {MethodProfiler.Message}"
			: $"Not loaded: {WhyNotLoaded}";
	}

	/// <summary>
	/// The plugin's file name in an assembly name (<c>Script.file.guid</c>), or the name as it is.
	/// </summary>
	public static string GetDisplayName(string assembly, out bool isPlugin)
	{
		var end = assembly.LastIndexOf('.');
		isPlugin = assembly.StartsWith(PluginPrefix, StringComparison.Ordinal) && end > PluginPrefix.Length;
		return isPlugin ? Path.GetFileNameWithoutExtension(assembly[PluginPrefix.Length..end]) : assembly;
	}

	/// <summary>
	/// Turns a capture into a sample, for the admin panel, comparisons and Carbon's own exports.
	/// Allocations and exceptions aren't attributed to methods; the exported file has them.
	/// </summary>
	public static unsafe void ToSample(MethodCapture capture, ref MonoProfiler.Sample sample)
	{
		sample.Clear();
		sample.Duration = capture.Seconds;

		var totalMs = capture.Seconds * 1000d;
		var handles = new Dictionary<string, ModuleHandle>();
		var assemblies = new Dictionary<string, MonoProfiler.AssemblyRecord>();

		foreach (var assembly in AssemblyLoadContext.All.SelectMany(x => x.Assemblies))
		{
			handles[assembly.GetName().Name] = assembly.ManifestModule.ModuleHandle;
		}

		foreach (var row in capture.ByMethod())
		{
			var split = row.Name.IndexOf('!');

			if (split <= 0 || !handles.TryGetValue(row.Name[..split], out var handle))
			{
				continue;
			}

			var assemblyName = row.Name[..split];

			if (!assemblies.TryGetValue(assemblyName, out var record))
			{
				var displayName = GetDisplayName(assemblyName, out var isPlugin);
				record.assembly_handle = handle;
				record.assembly_name = MonoProfiler.AssemblyMap.GetOrAdd(handle, _ => new MonoProfiler.AssemblyNameEntry
				{
					name = assemblyName,
					displayName = displayName,
					displayNameNonIncrement = displayName,
					profileType = isPlugin ? MonoProfilerConfig.ProfileTypes.Plugin : MonoProfilerConfig.ProfileTypes.Assembly
				});
			}

			var ownTime = (ulong)Math.Max(row.SelfMs * 1000d, 0d);
			record.calls += (ulong)row.Calls;
			record.total_time += ownTime;
			assemblies[assemblyName] = record;

			sample.Calls.Add(new MonoProfiler.CallRecord
			{
				assembly_handle = handle,
				method_handle = (MonoProfiler.MonoMethod*)(nint)(-1),
				assembly_name = record.assembly_name,
				method_name = row.Name[(split + 1)..],
				calls = (ulong)row.Calls,
				own_time = ownTime,
				own_time_percentage = GetPercentage(row.SelfMs),
				total_time = (ulong)Math.Max(row.InclusiveMs * 1000d, 0d),
				total_time_percentage = GetPercentage(row.InclusiveMs)
			});
		}

		foreach (var record in assemblies.Values)
		{
			var entry = record;
			entry.total_time_percentage = GetPercentage(entry.total_time * 0.001d);
			sample.Assemblies.Add(entry);
		}

		sample.Calls.Disabled = sample.Calls.Count == 0;

		double GetPercentage(double ms)
		{
			return totalMs <= 0d ? 0d : ms / totalMs * 100d;
		}
	}

	private static string GetProblem()
	{
		if (!IsLoaded)
		{
			return WhyNotLoaded;
		}

		if (IsBusy)
		{
			return "a capture is running already";
		}

		var instrumented = MethodProfiler.Instrumentation == MethodProfiler.InstrumentationState.Instrumented;
		var why = instrumented ? MethodProfiler.WhyNotCapturable() : MethodProfiler.WhyNotReady();
		return string.IsNullOrEmpty(why) ? null : why;
	}

	private static void Poll(Action<MethodCapture, string> onDone)
	{
		if (MethodProfiler.State is not (MethodProfiler.CaptureState.Done or MethodProfiler.CaptureState.Failed or MethodProfiler.CaptureState.Idle))
		{
			return;
		}

		_watch?.Destroy();
		_watch = null;

		var capture = MethodProfiler.State == MethodProfiler.CaptureState.Done ? MethodProfiler.LastCapture : null;

		try
		{
			if (capture == null)
			{
				Logger.Error($"Ferrite profiler: the capture failed: {MethodProfiler.Message}");
			}
			else
			{
				onDone?.Invoke(capture, _exportFile);
			}
		}
		finally
		{
			// Otherwise the methods stay rewritten and keep costing time
			if (!_keepInstrumented)
			{
				Revert();
			}
		}
	}
}
#endif
