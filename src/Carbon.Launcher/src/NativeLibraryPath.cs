using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Carbon.Launcher;

// Linux and macOS: the runtime's folder (bin/<rid>) goes first on the library path, as RustDedicated's script does
internal static unsafe class NativeLibraryPath
{
	// Set on the process started with the library path, so a path the loader ignores can't restart it forever
	private const string RestartedVariable = "CARBON_LAUNCHER_LIBRARY_PATH";

	public static string Variable => OperatingSystem.IsMacOS() ? "DYLD_LIBRARY_PATH" : "LD_LIBRARY_PATH";

	public static void Ensure(string exe, string folder, string[] args)
	{
		var current = Environment.GetEnvironmentVariable(Variable);
		if (current?.Split(Path.PathSeparator).FirstOrDefault() == folder || Environment.GetEnvironmentVariable(RestartedVariable) != null)
		{
			return;
		}

		var environment = Environment.GetEnvironmentVariables()
			.Cast<DictionaryEntry>()
			.Where(x => (string)x.Key != Variable)
			.Select(x => $"{x.Key}={x.Value}")
			.Append($"{Variable}={(string.IsNullOrEmpty(current) ? folder : $"{folder}{Path.PathSeparator}{current}")}")
			.Append($"{RestartedVariable}=1")
			.ToArray();

		Execute(exe, new[] { exe }.Concat(args).ToArray(), environment);
	}

	// execve: replaces this process (same pid, signals and standard streams), as the script's exec does
	private static void Execute(string path, string[] argv, string[] environment)
	{
		var libc = OperatingSystem.IsMacOS() ? "/usr/lib/libSystem.dylib" : "libc.so.6";
		if (!NativeLibrary.TryLoad(libc, out var library) || !NativeLibrary.TryGetExport(library, "execve", out var address))
		{
			Program.Fail($"Couldn't find execve in {libc}: start {Path.GetFileName(path)} with {Variable} starting with the server's runtime folder");
			return;
		}

		var execve = (delegate* unmanaged<byte*, byte**, byte**, int>)address;
		var nativePath = ToNative(path);
		var nativeArgv = ToNativeArray(argv);
		var nativeEnvironment = ToNativeArray(environment);

		execve((byte*)nativePath, (byte**)nativeArgv, (byte**)nativeEnvironment);

		// Only returns on failure
		Program.Fail($"Couldn't restart {Path.GetFileName(path)} with {Variable} set (errno {Marshal.GetLastSystemError()})");
	}

	private static nint ToNativeArray(string[] values)
	{
		var array = (nint*)Marshal.AllocHGlobal(sizeof(nint) * (values.Length + 1));
		for (var i = 0; i < values.Length; i++)
		{
			array[i] = ToNative(values[i]);
		}
		array[values.Length] = 0;
		return (nint)array;
	}

	private static nint ToNative(string value)
	{
		var bytes = Encoding.UTF8.GetBytes(value);
		var memory = Marshal.AllocHGlobal(bytes.Length + 1);
		Marshal.Copy(bytes, 0, memory, bytes.Length);
		((byte*)memory)[bytes.Length] = 0;
		return memory;
	}
}
