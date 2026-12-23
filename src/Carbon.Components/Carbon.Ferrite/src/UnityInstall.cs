using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Carbon.Loader;

/// <summary>
/// Removes what Carbon for Unity leaves in a server that moved to Ferrite. It has to run before <see cref="FrameworkResolver"/>
/// lists carbon/managed. The file that gives the Unity install away goes last, so an unfinished cleanup continues on the next start.
/// </summary>
public static class UnityInstall
{
	private const string ReplacedSuffix = ".update-old";
	private const string WindowsMarker = "doorstop_config.ini";
	private const string LinuxMarker = "libdoorstop.so";

	/// <summary>Files of Carbon for Unity that Carbon for Ferrite doesn't ship. Anything else in these folders is the server owner's.</summary>
	private static readonly string[] Leftovers =
	[
		"carbon/native/CarbonNative.dll",
		"carbon/native/libCarbonNative.so",
		"carbon/managed/lib/0Harmony.dll",
		"carbon/managed/lib/EntityFramework.SqlServer.dll",
		"carbon/managed/lib/EntityFramework.dll",
		"carbon/managed/lib/Humanizer.dll",
		"carbon/managed/lib/Microsoft.Bcl.AsyncInterfaces.dll",
		"carbon/managed/lib/Microsoft.CodeAnalysis.CSharp.Workspaces.dll",
		"carbon/managed/lib/Microsoft.CodeAnalysis.CSharp.dll",
		"carbon/managed/lib/Microsoft.CodeAnalysis.Workspaces.dll",
		"carbon/managed/lib/Microsoft.CodeAnalysis.dll",
		"carbon/managed/lib/Microsoft.Extensions.DependencyInjection.Abstractions.dll",
		"carbon/managed/lib/Microsoft.Extensions.Logging.Abstractions.dll",
		"carbon/managed/lib/Mono.Cecil.Mdb.dll",
		"carbon/managed/lib/Mono.Cecil.Pdb.dll",
		"carbon/managed/lib/Mono.Cecil.Rocks.dll",
		"carbon/managed/lib/Mono.Cecil.dll",
		"carbon/managed/lib/Mono.Data.Sqlite.dll",
		"carbon/managed/lib/Roslynator.CSharp.dll",
		"carbon/managed/lib/Roslynator.Core.dll",
		"carbon/managed/lib/System.Buffers.dll",
		"carbon/managed/lib/System.Collections.Immutable.dll",
		"carbon/managed/lib/System.Composition.AttributedModel.dll",
		"carbon/managed/lib/System.Composition.Convention.dll",
		"carbon/managed/lib/System.Composition.Hosting.dll",
		"carbon/managed/lib/System.Composition.Runtime.dll",
		"carbon/managed/lib/System.Composition.TypedParts.dll",
		"carbon/managed/lib/System.Data.SQLite.EF6.dll",
		"carbon/managed/lib/System.Data.SQLite.Linq.dll",
		"carbon/managed/lib/System.Diagnostics.DiagnosticSource.dll",
		"carbon/managed/lib/System.IO.Pipelines.dll",
		"carbon/managed/lib/System.Memory.dll",
		"carbon/managed/lib/System.Numerics.Vectors.dll",
		"carbon/managed/lib/System.Reflection.Metadata.dll",
		"carbon/managed/lib/System.Runtime.CompilerServices.Unsafe.dll",
		"carbon/managed/lib/System.Text.Encoding.CodePages.dll",
		"carbon/managed/lib/System.Text.Encodings.Web.dll",
		"carbon/managed/lib/System.Text.Json.dll",
		"carbon/managed/lib/System.Threading.Channels.dll",
		"carbon/managed/lib/System.Threading.Tasks.Extensions.dll",
		"carbon/managed/lib/System.ValueTuple.dll",
		"carbon/managed/lib/x64/SQLite.Interop.dll",
		"carbon/managed/lib/x86/SQLite.Interop.dll"
	];

	public static void Clean(string root, Action<string> log, Action<string> logError)
	{
		var windows = Mentions(Path.Combine(root, WindowsMarker), "Carbon.Preloader.dll");
		var linux = File.Exists(Path.Combine(root, LinuxMarker)) && Mentions(Path.Combine(root, "carbon", "tools", "environment.sh"), LinuxMarker);

		if (!windows && !linux)
		{
			return;
		}

		var files = new List<string>(Leftovers);
		if (windows)
		{
			files.Add("winhttp.dll");
		}

		log("Found files of Carbon for Unity, removing them");

		var removed = 0;
		var failed = files.Where(file => !Remove(Path.Combine(root, file), ref removed)).ToList();

		if (failed.Count == 0)
		{
			if (windows && !Remove(Path.Combine(root, WindowsMarker), ref removed))
			{
				failed.Add(WindowsMarker);
			}
			if (linux && !Remove(Path.Combine(root, LinuxMarker), ref removed))
			{
				failed.Add(LinuxMarker);
			}
		}

		log($"Removed {removed:n0} files of Carbon for Unity");

		if (failed.Count > 0)
		{
			logError($"Couldn't remove these files of Carbon for Unity yet, trying again on the next start: {string.Join(", ", failed)}");
		}
	}

	private static bool Mentions(string file, string text)
	{
		try
		{
			return File.Exists(file) && File.ReadAllText(file).Contains(text, StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	/// <summary>Deletes the file, or renames it when it's in use. Returns whether nothing of it is left.</summary>
	private static bool Remove(string file, ref int removed)
	{
		var replaced = file + ReplacedSuffix;
		TryDelete(replaced);

		if (File.Exists(file))
		{
			if (!TryDelete(file))
			{
				try
				{
					File.Move(file, replaced);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					return false;
				}
			}

			removed++;
		}

		return !File.Exists(replaced);
	}

	private static bool TryDelete(string file)
	{
		try
		{
			File.Delete(file);
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}
}
