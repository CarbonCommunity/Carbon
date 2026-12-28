using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Carbon.Generator;

/// <summary>
/// How many classes each type of some assemblies builds on. Keeps a hash and a number for each name,
/// because the assemblies themselves would take over 100 MB for as long as the server runs.
/// </summary>
internal sealed class TypeDepths
{
	private readonly ulong[] _names;
	private readonly byte[] _depths;

	/// <param name="files">Assemblies with the types to look up.</param>
	/// <param name="baseFiles">Assemblies only their base classes come from.</param>
	public TypeDepths(string[] files, string[] baseFiles)
	{
		var readers = new List<PEReader>();
		var types = new Dictionary<(string Assembly, string Name), (MetadataReader Assembly, EntityHandle BaseType)>();

		try
		{
			AddTypes(files, readers, types);
			var names = types.Keys.Where(x => x.Assembly == null).ToArray();
			AddTypes(baseFiles, readers, types);

			_names = new ulong[names.Length];
			_depths = new byte[names.Length];

			for (int i = 0; i < names.Length; i++)
			{
				var (assembly, baseType) = types[names[i]];

				_names[i] = Hash(names[i].Name);
				_depths[i] = (byte)Count(assembly, baseType, types);
			}

			Array.Sort(_names, _depths);
		}
		finally
		{
			for (int i = 0; i < readers.Count; i++)
			{
				readers[i].Dispose();
			}
		}
	}

	public int Get(string typeName)
	{
		var i = Array.BinarySearch(_names, Hash(typeName));
		return i < 0 ? 0 : _depths[i];
	}

	private static void AddTypes(string[] files, List<PEReader> readers, Dictionary<(string, string), (MetadataReader, EntityHandle)> types)
	{
		for (int i = 0; i < files.Length; i++)
		{
			try
			{
				var reader = new PEReader(File.OpenRead(files[i]), PEStreamOptions.PrefetchMetadata);
				readers.Add(reader);

				if (reader.HasMetadata)
				{
					AddTypes(reader.GetMetadataReader(), types);
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Failed {files[i]} ({ex.Message})\n{ex.StackTrace}");
			}
		}
	}

	private static void AddTypes(MetadataReader assembly, Dictionary<(string, string), (MetadataReader, EntityHandle)> types)
	{
		var assemblyName = assembly.GetString(assembly.GetAssemblyDefinition().Name);
		var shortNames = new List<(string, EntityHandle)>();

		foreach (var handle in assembly.TypeDefinitions)
		{
			var type = assembly.GetTypeDefinition(handle);
			var name = GetName(assembly, handle);

			types[(assemblyName, name)] = (assembly, type.BaseType);

			if (!types.ContainsKey((null, name)))
			{
				types.Add((null, name), (assembly, type.BaseType));
			}

			if (!type.IsNested && !type.Namespace.IsNil)
			{
				shortNames.Add((assembly.GetString(type.Name), type.BaseType));
			}
		}

		// After the full names, so a type without a namespace wins over the short name of another
		foreach (var (name, baseType) in shortNames)
		{
			if (!types.ContainsKey((null, name)))
			{
				types.Add((null, name), (assembly, baseType));
			}
		}
	}

	private static int Count(MetadataReader assembly, EntityHandle baseType, Dictionary<(string, string), (MetadataReader, EntityHandle)> types)
	{
		var depth = 0;

		while (depth < byte.MaxValue && !baseType.IsNil)
		{
			switch (baseType.Kind)
			{
				case HandleKind.TypeDefinition:
					baseType = assembly.GetTypeDefinition((TypeDefinitionHandle)baseType).BaseType;
					break;

				case HandleKind.TypeReference:
					var name = GetName(assembly, baseType);

					if (!types.TryGetValue((GetAssembly(assembly, baseType), name), out var type) && !types.TryGetValue((null, name), out type))
					{
						return depth;
					}

					(assembly, baseType) = type;
					break;

				case HandleKind.TypeSpecification:
					var signature = assembly.GetBlobReader(assembly.GetTypeSpecification((TypeSpecificationHandle)baseType).Signature);

					if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
					{
						return depth;
					}

					signature.ReadCompressedInteger();
					baseType = signature.ReadTypeHandle();
					continue;

				default:
					return depth;
			}

			depth++;
		}

		return depth;
	}

	private static string GetName(MetadataReader assembly, EntityHandle handle)
	{
		EntityHandle parent;
		StringHandle @namespace, name;

		if (handle.Kind == HandleKind.TypeDefinition)
		{
			var type = assembly.GetTypeDefinition((TypeDefinitionHandle)handle);
			(parent, @namespace, name) = (type.GetDeclaringType(), type.Namespace, type.Name);
		}
		else
		{
			var type = assembly.GetTypeReference((TypeReferenceHandle)handle);
			(parent, @namespace, name) = (type.ResolutionScope.Kind == HandleKind.TypeReference ? type.ResolutionScope : default, type.Namespace, type.Name);
		}

		return !parent.IsNil ? $"{GetName(assembly, parent)}/{assembly.GetString(name)}"
			: @namespace.IsNil ? assembly.GetString(name) : $"{assembly.GetString(@namespace)}.{assembly.GetString(name)}";
	}

	private static string GetAssembly(MetadataReader assembly, EntityHandle type)
	{
		while (type.Kind == HandleKind.TypeReference)
		{
			type = assembly.GetTypeReference((TypeReferenceHandle)type).ResolutionScope;
		}

		return type.Kind == HandleKind.AssemblyReference ? assembly.GetString(assembly.GetAssemblyReference((AssemblyReferenceHandle)type).Name) : null;
	}

	private static ulong Hash(string name)
	{
		var hash = 14695981039346656037UL;

		for (int i = 0; i < name.Length; i++)
		{
			hash = (hash ^ name[i]) * 1099511628211UL;
		}

		return hash;
	}
}
