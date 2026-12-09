using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Carbon.Launcher;

// Starts the Ferrite server with Carbon, leaving the server's files untouched (docs/FERRITE-LAUNCHER.md)
internal static class Program
{
	// Set on the child process that prepares Carbon
	private const string PrepareVariable = "CARBON_LAUNCHER_PREPARE";

	private const string ServerApp = "ferrite-server.dll";

	private static int Main(string[] args)
	{
		var exe = Environment.ProcessPath ?? Fail("Couldn't find the launcher's own path");
		var root = Path.GetDirectoryName(exe) ?? Fail("Couldn't find the server's folder");
		var exeName = Path.GetFileName(exe);

		var bin = Path.Combine(root, "bin");
		var carbon = Path.Combine(root, "carbon", "managed", "Carbon.Ferrite.dll");
		var server = Path.Combine(bin, ServerApp);

		if (!Hostfxr.TryFind(bin, out var dotnetRoot, out var hostfxrPath))
		{
			Fail($"Couldn't find the server's .NET runtime (bin/<platform>/host/fxr/<version>/{Hostfxr.LibraryName}). Put {exeName} next to RustDedicated, in '{root}'.");
		}

		// RustDedicated's script puts the runtime's folder on the library path before the server starts: Steam's API loads
		// Steam's client library by its bare name. The loader reads that path when the process starts, so start again with it.
		if (!OperatingSystem.IsWindows())
		{
			NativeLibraryPath.Ensure(exe, dotnetRoot, args);
		}

		var hostfxr = Hostfxr.Load(hostfxrPath);

		if (Environment.GetEnvironmentVariable(PrepareVariable) != null)
		{
			return hostfxr.Run(exe, dotnetRoot, carbon, args, null);
		}

		if (!File.Exists(server))
		{
			Fail($"'{server}' is missing: {exeName} goes next to RustDedicated, in the server's folder.");
		}

		if (args.Any(x => x.Equals("-carbon.disable", StringComparison.OrdinalIgnoreCase)))
		{
			Log("Disabled with -carbon.disable: starting the server vanilla");
			return hostfxr.Run(exe, dotnetRoot, server, args, null);
		}

		if (!File.Exists(carbon))
		{
			Fail($"Carbon isn't installed: '{carbon}' is missing. Extract Carbon's Ferrite build into '{root}'.");
		}

		var prepared = Prepare(exe, args);
		if (prepared != 0)
		{
			Fail($"Preparing Carbon failed (exit code {prepared}), so the server didn't start. Start it with RustDedicated to run it vanilla.");
		}

		return hostfxr.Run(exe, dotnetRoot, server, args, context => Configure(context, root));
	}

	// Runs in its own process: the patched assemblies must exist before the server's runtime starts
	private static int Prepare(string exe, string[] args)
	{
		var start = new ProcessStartInfo(exe) { UseShellExecute = false };
		foreach (var arg in args)
		{
			start.ArgumentList.Add(arg);
		}
		start.Environment[PrepareVariable] = "1";

		try
		{
			using var process = Process.Start(start) ?? throw new InvalidOperationException("no process");
			process.WaitForExit();
			return process.ExitCode;
		}
		catch (Exception ex)
		{
			Fail($"Couldn't start preparing Carbon ({ex.Message})");
			return 1;
		}
	}

	// Points the server's assemblies at the patched copies and hooks Carbon in; returns an error or null
	private static string Configure(Hostfxr.Context context, string root)
	{
		var folder = Path.Combine(root, "carbon", "ferrite", "patched");
		if (!Directory.Exists(folder))
		{
			return $"'{folder}' is missing";
		}

		var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
		var patched = Directory.GetFiles(folder, "*.dll").ToDictionary(x => Path.GetFileName(x), x => x, comparer);

		var trusted = context.Get("TRUSTED_PLATFORM_ASSEMBLIES");
		if (string.IsNullOrEmpty(trusted))
		{
			return "The runtime has no trusted platform assemblies";
		}

		var swapped = new HashSet<string>(comparer);
		var assemblies = new List<string>();
		foreach (var entry in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			var name = Path.GetFileName(entry);
			if (patched.TryGetValue(name, out var path))
			{
				swapped.Add(name);
				assemblies.Add(path);
			}
			else
			{
				assemblies.Add(entry);
			}
		}

		if (!swapped.Contains("Assembly-CSharp.dll"))
		{
			return $"'{folder}' has no Assembly-CSharp.dll for the server to load";
		}

		foreach (var path in patched.Where(x => !swapped.Contains(x.Key)))
		{
			Log($"Left out '{path.Value}': it isn't one of the server's assemblies");
		}

		var error = context.Set("TRUSTED_PLATFORM_ASSEMBLIES", string.Join(Path.PathSeparator, assemblies));
		if (error != null)
		{
			return error;
		}

		var hook = Path.Combine(root, "carbon", "managed", "Carbon.Ferrite.dll");
		var existing = context.Get("STARTUP_HOOKS");
		error = context.Set("STARTUP_HOOKS", string.IsNullOrEmpty(existing) ? hook : $"{hook}{Path.PathSeparator}{existing}");
		if (error != null)
		{
			return error;
		}

		Log($"Starting the server with {swapped.Count} of Rust's assemblies from carbon/ferrite/patched");
		return null;
	}

	internal static void Log(string message)
	{
		Console.WriteLine($"[Carbon] {message}");
	}

	internal static string Fail(string message)
	{
		Console.Error.WriteLine($"[Carbon] {message}");
		Environment.Exit(1);
		return null;
	}
}
