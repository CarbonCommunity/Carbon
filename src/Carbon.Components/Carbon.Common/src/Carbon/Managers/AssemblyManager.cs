using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Carbon.Commands;
using Command = Carbon.Commands.Command;

namespace Carbon.Managers;
#pragma warning disable IDE0051

/// <summary>
/// Loads Carbon's addon assemblies (components, extensions, hooks, modules) and
/// resolves references for the plugin compiler.
/// </summary>
public class AssemblyManager : FacepunchBehaviour
{
	private LibraryLoader _library;

	/// <summary>
	/// Rewriters applied to third-party assemblies before they load. Optional packages
	/// (like the Harmony mod compatibility layer) register theirs here.
	/// </summary>
	public List<AssemblyConverter> Converters { get; } = new();

	public IReadOnlyList<string> RefBlacklist => _blacklistLibs;
	public IReadOnlyList<string> RefWhitelist => _whitelistLibs;
	public IReadOnlyList<string> RefProxy => _proxyLibs;

	public ComponentManager Components { get; private set; }
	public ExtensionManager Extensions { get; private set; }
	public HookAssemblyManager Hooks { get; private set; }
	public ModuleAssemblyManager Modules { get; private set; }

	private void Awake()
	{
		_library = LibraryLoader.Instance;

		Components = gameObject.AddComponent<ComponentManager>();
		Extensions = gameObject.AddComponent<ExtensionManager>();
		Hooks = gameObject.AddComponent<HookAssemblyManager>();
		Modules = gameObject.AddComponent<ModuleAssemblyManager>();

#if DEBUG
		Services.Commands.RegisterCommand(new Command.RCon
		{
			Name = "c.assembly",
			Callback = arg => CMDAssemblyInfo(arg)
		}, out _);
#endif
	}

	/// <summary>Runs every applicable converter over <paramref name="raw"/>. Returns false when the assembly got rejected.</summary>
	public bool Convert(string file, AddonType type, ref byte[] raw)
	{
		foreach (var converter in Converters)
		{
			if (!converter.Handles(type))
			{
				continue;
			}

			ConversionResult result;
			try
			{
				result = converter.Convert(file, type, ref raw);
			}
			catch (Exception ex)
			{
				Logger.Error($" >> {converter.Name} conversion threw for '{file}'", ex);
				result = ConversionResult.Fail;
			}

			if (result == ConversionResult.Fail || raw == null)
			{
				Logger.Warn($" >> Failed {converter.Name} conversion for '{file}'");
				return false;
			}
		}

		return true;
	}

	public byte[] Read(string file, string[] directories = null) => Find(file, directories)?.Raw;

	internal CachedAssembly FindLoaded(string name)
	{
		var assembly = _library.GetDomain().GetAssemblies().FirstOrDefault(asm => asm.GetName().Name.Equals(name));

		if (assembly == null || assembly.IsDynamic)
		{
			return null;
		}

#if FERRITE
		return assembly.Location == string.Empty ? null : new CachedAssembly { Name = name, Raw = File.ReadAllBytes(assembly.Location), Assembly = assembly };
#else
		return new CachedAssembly { Name = name, Assembly = assembly };
#endif
	}

	internal CachedAssembly Find(string file, string[] directories = null)
	{
		if (FindLoaded(file) is { } loaded)
		{
			return loaded;
		}

#if FERRITE
		if (Defines.GetRustPatchedFile(file) is { } patched)
		{
			return new CachedAssembly { Name = file, Raw = File.ReadAllBytes(patched) };
		}
#endif

		foreach(var extension in Extensions.Loaded.Values)
		{
			if (Path.GetFileName(extension.Key) != file)
			{
				continue;
			}

			if (Extensions._loader.ReadFromCache(file) is { } read)
			{
				return read;
			}
		}

		foreach (string expr in _blacklistLibs)
		{
			if (Regex.IsMatch(file, expr))
			{
				break;
			}

			var result = _library.ResolveAssembly(file, $"{this}", directories);

			if (result != null)
			{
				return result;
			}
		}

		return null;
	}

	public bool IsType<T>(Assembly assembly, out IEnumerable<Type> output)
	{
		try
		{
			output = assembly.GetTypes().Where(type => typeof(T).IsAssignableFrom(type));
			return output.Count() > 0;
		}
		catch
#if DEBUG
		(Exception ex)
		{
			Logger.Error($"Failed IsType<{typeof(T).FullName}>", ex);
#else
		{
#endif
			output = default;
			return false;
		}
	}

	private void CMDAssemblyInfo(Command.Args arg)
	{
		int count = 0;
		TextTable table = new();

		table.AddColumns("#", "Assembly", "Version", "Dynamic", "Location");

		foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
		{
			table.AddRow(
				$"{count++:n0}",
				assembly.GetName().Name,
				$"{assembly.GetName().Version}",
				$"{assembly.IsDynamic}",
				(assembly.IsDynamic) ? string.Empty : assembly.Location
			);
		}

		arg.ReplyWith(table.ToString());
	}

	private static readonly IReadOnlyList<string> _blacklistLibs = [
		@"^Carbon\.Bootstrap|Preloader$",
		@"^Carbon\..+_\d{4}\.\d{2}\.\d{2}\.\d{4}$",
	];

	private static readonly IReadOnlyList<string> _whitelistLibs = [
		"mscorlib",
		"netstandard",

		"System.Core",
		"System.Data",
		"System.Drawing",
#if FERRITE
		"System.Drawing.Common",
		"System.Private.Windows.Core",
		"System.Private.Windows.GdiPlus",
#endif
		"System.Globalization",
		"System.Management",
		"System.Net.Http",
		"System.Memory",
		"System.Runtime.CompilerServices.Unsafe",
		"System.Runtime",
		"System.Threading.Tasks.Extensions",
		"System.Xml.Linq",
		"System.Xml.Serialization",
		"System.Xml",
		"System",

		"Carbon",
		"Carbon.Common",
		"Carbon.SDK",
		"Carbon.Test",
		"Carbon.Startup",
		"Carbon.Profiler",

#if FERRITE
		"JetBrains.Annotations",
#endif
		"MySql.Data",
		"MySqlConnector",
		"protobuf-net.Core",
		"protobuf-net",
		"websocket-sharp",

		"Assembly-CSharp-firstpass",
		"Assembly-CSharp",

		"ZString",
		"Fleck",
		"Newtonsoft.Json",
		"Ionic.Zip.Reduced",

		"Cronos",
		"BoomlagoonJSON",
		"Facepunch.BurstCloth",
		"Facepunch.Console",
		"Facepunch.Network",
		"Facepunch.Rcon",
		"Facepunch.Raknet",
		"Facepunch.Sqlite",
		"Facepunch.System",
#if UNIX
		"Facepunch.Steamworks.Posix",
#else
		"Facepunch.Steamworks.Win64",
#endif
		"Facepunch.SteamNetworking",
		"Facepunch.Unity",
		"Facepunch.UnityEngine",
		"Facepunch.Nexus",
		"Facepunch.Ping",
		"UniTask",
		"UniTask.Addressables",
		"UniTask.DOTween",
		"UniTask.Linq",
		"UniTask.TextMeshPro",

		"Rust.Data",
		"Rust.FileSystem",
		"Rust.Global",
		"Rust.Harmony",
		"Rust.Localization",
		"Rust.Platform.Common",
		"Rust.Platform",
		"Rust.UI",
		"Rust.Workshop",
		"Rust.World",
		"Rust.Clans",
		"Rust.Clans.Local",

		"Unity.Mathematics",
		"Unity.Timeline",
		"UnityEngine.AIModule",
		"UnityEngine.AssetBundleModule",
		"UnityEngine.AnimationModule",
		"UnityEngine.CoreModule",
		"UnityEngine.ImageConversionModule",
		"UnityEngine.ParticleSystemModule",
		"UnityEngine.PhysicsModule",
		"UnityEngine.SharedInternalsModule",
		"UnityEngine.TerrainModule",
		"UnityEngine.TerrainPhysicsModule",
		"UnityEngine.TextRenderingModule",
		"UnityEngine.UI",
		"UnityEngine.UIModule",
		"UnityEngine.UnityWebRequestAssetBundleModule",
		"UnityEngine.UnityWebRequestAudioModule",
		"UnityEngine.UnityWebRequestModule",
		"UnityEngine.UnityWebRequestTextureModule",
		"UnityEngine.UnityWebRequestWWWModule",
		"UnityEngine.VehiclesModule",
		"UnityEngine",

#if WIN
		"Facepunch.Steamworks.Win64",
#elif UNIX
		"Facepunch.Steamworks.Posix",
#endif
	];

	private static readonly IReadOnlyList<string> _proxyLibs = [
		"Carbon.Proxy",
	];
}
