using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Carbon.Launcher;

// https://github.com/dotnet/runtime/blob/main/docs/design/features/native-hosting.md (char_t: UTF-16 on Windows, UTF-8 elsewhere)
internal sealed unsafe class Hostfxr
{
	public static string LibraryName => OperatingSystem.IsWindows() ? "hostfxr.dll" : OperatingSystem.IsMacOS() ? "libhostfxr.dylib" : "libhostfxr.so";

	[StructLayout(LayoutKind.Sequential)]
	private struct InitializeParameters
	{
		public nuint Size;
		public nint HostPath;
		public nint DotnetRoot;
	}

	private delegate* unmanaged<int, nint*, InitializeParameters*, nint*, int> _initialize;
	private delegate* unmanaged<nint, nint, nint*, int> _getProperty;
	private delegate* unmanaged<nint, nint, nint, int> _setProperty;
	private delegate* unmanaged<nint, int> _runApp;
	private delegate* unmanaged<nint, int> _close;

	// The newest host/fxr/<version>/hostfxr under bin or bin/<rid>
	public static bool TryFind(string bin, out string dotnetRoot, out string library)
	{
		dotnetRoot = null;
		library = null;

		if (!Directory.Exists(bin))
		{
			return false;
		}

		Version best = null;
		foreach (var root in Directory.GetDirectories(bin).Prepend(bin))
		{
			var fxr = Path.Combine(root, "host", "fxr");
			if (!Directory.Exists(fxr))
			{
				continue;
			}

			foreach (var folder in Directory.GetDirectories(fxr))
			{
				var path = Path.Combine(folder, LibraryName);
				if (!File.Exists(path) || !Version.TryParse(Path.GetFileName(folder).Split('-')[0], out var version) || version <= best)
				{
					continue;
				}

				best = version;
				dotnetRoot = root;
				library = path;
			}
		}

		return library != null;
	}

	public static Hostfxr Load(string path)
	{
		if (!NativeLibrary.TryLoad(path, out var library))
		{
			Program.Fail($"Couldn't load '{path}'");
		}

		nint Export(string name)
		{
			if (!NativeLibrary.TryGetExport(library, name, out var address))
			{
				Program.Fail($"'{path}' has no {name}");
			}

			return address;
		}

		return new Hostfxr
		{
			_initialize = (delegate* unmanaged<int, nint*, InitializeParameters*, nint*, int>)Export("hostfxr_initialize_for_dotnet_command_line"),
			_getProperty = (delegate* unmanaged<nint, nint, nint*, int>)Export("hostfxr_get_runtime_property_value"),
			_setProperty = (delegate* unmanaged<nint, nint, nint, int>)Export("hostfxr_set_runtime_property_value"),
			_runApp = (delegate* unmanaged<nint, int>)Export("hostfxr_run_app"),
			_close = (delegate* unmanaged<nint, int>)Export("hostfxr_close")
		};
	}

	// Runs the app as "dotnet app args" would; configure changes runtime properties first and returns an error or null
	public int Run(string host, string dotnetRoot, string app, string[] args, Func<Context, string> configure)
	{
		var arguments = new[] { app }.Concat(args).Select(ToNative).ToArray();
		var hostPath = ToNative(host);
		var root = ToNative(dotnetRoot);

		try
		{
			var parameters = new InitializeParameters
			{
				Size = (nuint)sizeof(InitializeParameters),
				HostPath = hostPath,
				DotnetRoot = root
			};

			nint handle = 0;
			int result;
			fixed (nint* argv = arguments)
			{
				result = _initialize(arguments.Length, argv, &parameters, &handle);
			}

			if (result < 0 || handle == 0)
			{
				Program.Fail($"Couldn't start .NET for '{app}' (hostfxr 0x{result:x8})");
			}

			try
			{
				var error = configure?.Invoke(new Context(this, handle));
				if (error != null)
				{
					Program.Fail(error);
				}

				return _runApp(handle);
			}
			finally
			{
				_close(handle);
			}
		}
		finally
		{
			foreach (var argument in arguments)
			{
				Marshal.FreeHGlobal(argument);
			}
			Marshal.FreeHGlobal(hostPath);
			Marshal.FreeHGlobal(root);
		}
	}

	public readonly struct Context(Hostfxr hostfxr, nint handle)
	{
		public string Get(string name)
		{
			var nativeName = ToNative(name);
			try
			{
				nint value = 0;
				var result = hostfxr._getProperty(handle, nativeName, &value);
				return result < 0 || value == 0 ? null : FromNative(value);
			}
			finally
			{
				Marshal.FreeHGlobal(nativeName);
			}
		}

		public string Set(string name, string value)
		{
			var nativeName = ToNative(name);
			var nativeValue = ToNative(value);
			try
			{
				var result = hostfxr._setProperty(handle, nativeName, nativeValue);
				return result < 0 ? $"Couldn't set the runtime's {name} (hostfxr 0x{result:x8})" : null;
			}
			finally
			{
				Marshal.FreeHGlobal(nativeName);
				Marshal.FreeHGlobal(nativeValue);
			}
		}
	}

	// Free with Marshal.FreeHGlobal
	private static nint ToNative(string value)
	{
		if (OperatingSystem.IsWindows())
		{
			return Marshal.StringToHGlobalUni(value);
		}

		var bytes = Encoding.UTF8.GetBytes(value);
		var memory = Marshal.AllocHGlobal(bytes.Length + 1);
		Marshal.Copy(bytes, 0, memory, bytes.Length);
		((byte*)memory)[bytes.Length] = 0;
		return memory;
	}

	private static string FromNative(nint value)
	{
		return OperatingSystem.IsWindows() ? Marshal.PtrToStringUni(value) : Marshal.PtrToStringUTF8(value);
	}
}
