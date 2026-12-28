using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;

namespace Carbon.Managers;

/// <summary>What kind of addon an assembly is being loaded as.</summary>
public enum AddonType
{
	Default,
	Extension,
	HarmonyMod,
	Module
}

public enum ConversionResult
{
	Success,
	Fail,
	Skip
}

/// <summary>
/// Rewrites an assembly before it gets loaded, e.g. to remap references to another framework.
/// Register instances in <see cref="AssemblyManager.Converters"/>.
/// </summary>
public abstract class AssemblyConverter
{
	public abstract string Name { get; }

	public abstract bool Handles(AddonType type);

	/// <summary>Replace <paramref name="raw"/> with the converted bytes. Return <see cref="ConversionResult.Fail"/> to block loading.</summary>
	public abstract ConversionResult Convert(string file, AddonType type, ref byte[] raw);
}

/// <summary>An assembly loaded by Carbon, with the raw bytes it was loaded from.</summary>
public class CachedAssembly
{
	private byte[] _raw;

	public string Name { get; internal set; }
	public Assembly Assembly { get; internal set; }

#if FERRITE
	public byte[] Raw { get => _raw; internal set => _raw = value; }
#else
	/// <summary>Only set for what doesn't get loaded: Mono holds the file of every loaded assembly, so another copy would only cost memory.</summary>
	public byte[] Raw { get => _raw ?? CopyImage(); internal set => _raw = value; }

	private unsafe byte[] CopyImage()
	{
		var image = MonoProfiler.MonoImage.handle_to_image(Assembly.ManifestModule.ModuleHandle);
		var raw = new byte[image->raw_data_len];
		Marshal.Copy((IntPtr)image->raw_data, raw, 0, raw.Length);
		return raw;
	}
#endif

	internal unsafe PortableExecutableReference CreateReference()
	{
#if !FERRITE
		if (_raw == null)
		{
			var image = MonoProfiler.MonoImage.handle_to_image(Assembly.ManifestModule.ModuleHandle);
			return AssemblyMetadata.Create(ModuleMetadata.CreateFromImage((IntPtr)image->raw_data, (int)image->raw_data_len)).GetReference();
		}
#endif

		using var stream = new MemoryStream(_raw);
		return MetadataReference.CreateFromStream(stream);
	}
}
