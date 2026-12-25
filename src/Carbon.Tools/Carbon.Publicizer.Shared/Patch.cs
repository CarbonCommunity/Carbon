using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using FieldAttributes = Mono.Cecil.FieldAttributes;

namespace Carbon.Publicizer;

#pragma warning disable

public class Patch : IDisposable
{
	public static CarbonAssemblyResolver AssemblyResolver;
	public static Dictionary<Assembly, string> PatchMapping = new();

	public static Action<(string path, byte[] buffer)> onBufferUpdate;
	public static Action<(string path, byte[] buffer)> onPatchUpdate;

	public static string CarbonModifierDirectory;
	public static string CarbonManagedDirectory;
	public static string RustManagedDirectory;

	public static bool IsFerrite;

	/// <summary>Fields packages want added to Rust types (target type, field name, field type).</summary>
	public static List<(string TargetType, string FieldName, TypeReference FieldType)> InjectedFields { get; } = new();

	public static AssemblyDefinition bootstrap;
	public static AssemblyDefinition common;
	public static AssemblyDefinition facepunchSystem;

	public AssemblyDefinition assembly;
	public ReaderParameters readerParameters;

	public static void Init(string carbonModifierDir, string carbonManagedDir, string rustManagedDir)
	{
		CarbonModifierDirectory = carbonModifierDir;
		CarbonManagedDirectory = carbonManagedDir;
		RustManagedDirectory = rustManagedDir;
		IsFerrite = !string.IsNullOrEmpty(rustManagedDir) && File.Exists(Path.Combine(rustManagedDir, "Ferrite.Engine.dll"));

		if (!string.IsNullOrEmpty(carbonManagedDir))
		{
			TryLoadCommonAssembly(ref common, Path.Combine(carbonManagedDir, "Carbon.Common.dll"));
			TryLoadCommonAssembly(ref bootstrap, Path.Combine(carbonManagedDir, "Carbon.Bootstrap.dll"));
		}

		if (!string.IsNullOrEmpty(rustManagedDir))
		{
			TryLoadCommonAssembly(ref facepunchSystem, Path.Combine(rustManagedDir, "Facepunch.System.dll"));
		}

		static void TryLoadCommonAssembly(ref AssemblyDefinition definition, string path)
		{
			if (!File.Exists(path))
			{
				return;
			}
			definition = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(path)));
		}

		BuiltInPatches.Current =
		[
			new AssemblyCSharp(),
			new RustHarmony()
		];

		Components.Modifier.CollectAll(carbonModifierDir);
	}
	public static void Uninit()
	{
		// Anything left here would stay in memory for as long as the server runs
		BuiltInPatches.Current = null;
		AssemblyResolver = null;
		bootstrap = null;
		common = null;
		facepunchSystem = null;
		InjectedFields.Clear();
		Components.Modifier.ReleaseLibraries();
	}

	public string GetFullPath() => Path.Combine(filePath, fileName);

	public byte[] processed;
	public string filePath;
	public string fileName;
	public int modifiers;
	public int members;

	public bool ShouldPublicize => Config.Singleton.Publicizer.PublicizedAssemblies.Any(x => fileName.StartsWith(x, StringComparison.OrdinalIgnoreCase));

	public class CarbonAssemblyResolver : BaseAssemblyResolver
	{
		private readonly IDictionary<string, AssemblyDefinition> _cache = new Dictionary<string, AssemblyDefinition> (StringComparer.Ordinal);

		public override AssemblyDefinition Resolve(AssemblyNameReference name)
		{
			return Resolve(name, new ReaderParameters());
		}

		public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
		{
			if (_cache.TryGetValue(name.FullName, out var assembly))
				return assembly;

			parameters ??= new ReaderParameters();
			parameters.AssemblyResolver = this;
			parameters.InMemory = true;

			// Cecil's defaults ("." and "bin") come first and are indexed recursively, so they can shadow
			// the directories added for the target (e.g. a Unity server's facades under the working directory
			// winning over Ferrite's .NET runtime): search the added directories first
			var directories = GetSearchDirectories().OrderBy(IsDefaultSearchDirectory);
			foreach (var directory in directories)
			{
				if (!GetDirectoryIndex(directory).TryGetValue(name.Name, out var file))
				{
					continue;
				}

				try
				{
					assembly = AssemblyDefinition.ReadAssembly(file, parameters);
				}
				catch { }

				if (assembly != null)
				{
					break;
				}
			}

			_cache [name.FullName] = assembly;
			return assembly;
		}

		private static bool IsDefaultSearchDirectory(string directory)
		{
			return directory is "." or "bin";
		}

		private readonly Dictionary<string, Dictionary<string, string>> _directoryIndex = new(StringComparer.OrdinalIgnoreCase);

		private Dictionary<string, string> GetDirectoryIndex(string directory)
		{
			if (_directoryIndex.TryGetValue(directory, out var index))
			{
				return index;
			}

			index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (Directory.Exists(directory))
			{
				foreach (var file in Directory.GetFiles(directory, "*.dll", SearchOption.AllDirectories))
				{
					var fileName = Path.GetFileNameWithoutExtension(file);
					if (!index.ContainsKey(fileName))
					{
						index[fileName] = file;
					}
				}
			}

			return _directoryIndex[directory] = index;
		}

		public void RegisterAssembly (AssemblyDefinition assembly)
		{
			if (assembly == null)
				throw new ArgumentNullException (nameof(assembly));

			var name = assembly.Name.FullName;
			if (_cache.ContainsKey (name))
				return;

			_cache [name] = assembly;
		}

		protected override void Dispose (bool disposing)
		{
			foreach (var assembly in _cache.Values)
				assembly.Dispose ();

			_cache.Clear ();

			base.Dispose (disposing);
		}
	}

	public Patch(string path, string name)
	{
		filePath = path;
		fileName = name;

		if (AssemblyResolver == null)
		{
			AssemblyResolver = new();
			AssemblyResolver.AddSearchDirectory(RustManagedDirectory);

			var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
			if (IsFerrite && !string.IsNullOrEmpty(runtimeDirectory))
			{
				AssemblyResolver.AddSearchDirectory(runtimeDirectory);
			}
		}

		readerParameters = new ReaderParameters { AssemblyResolver = AssemblyResolver };
	}

	public static string InputDirectory;

	public virtual bool Execute()
	{
		if (assembly == null)
		{
			var input = string.IsNullOrEmpty(InputDirectory) ? GetFullPath() : Path.Combine(InputDirectory, fileName);
			assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(input)), readerParameters);
		}

		if (!ShouldPublicize)
		{
			return false;
		}

		Components.Modifier.ApplyModifiers(fileName, assembly, ref modifiers, ref members);
		Publicize();
		return true;
	}

	public void SetAssemblyMetadata(string key, string value)
	{
		var module = assembly.MainModule;
		var attributes = assembly.CustomAttributes;

		for (var i = attributes.Count - 1; i >= 0; i--)
		{
			var existing = attributes[i];
			if (existing.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute"
			    && existing.ConstructorArguments.Count == 2 && (string)existing.ConstructorArguments[0].Value == key)
			{
				attributes.RemoveAt(i);
			}
		}

		var attributeType = new TypeReference("System.Reflection", "AssemblyMetadataAttribute", module, module.TypeSystem.CoreLibrary);
		var constructor = new MethodReference(".ctor", module.TypeSystem.Void, attributeType) { HasThis = true };
		constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
		constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));

		var attribute = new CustomAttribute(module.ImportReference(constructor));
		attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, key));
		attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, value));
		attributes.Add(attribute);
	}

	public static string ReadAssemblyMetadata(string file, string key)
	{
		using var definition = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(file)));

		foreach (var attribute in definition.CustomAttributes)
		{
			if (attribute.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute"
			    && attribute.ConstructorArguments.Count == 2 && (string)attribute.ConstructorArguments[0].Value == key)
			{
				return attribute.ConstructorArguments[1].Value as string;
			}
		}

		return null;
	}

	public void UpdateBuffer()
	{
		if (processed != null)
			return;

		using var memoryStream = new MemoryStream();
		assembly.Write(memoryStream);
		processed = memoryStream.ToArray();
		onBufferUpdate?.Invoke((fileName, processed));
	}

	public void Write(string path)
	{
		UpdateBuffer();
		try
		{
			File.WriteAllBytes(path, processed);

			Dispose();
		}
		catch (Exception ex)
		{
			Console.WriteLine(ex);
		}
	}

	public void Load()
	{
		UpdateBuffer();
		var assembly = Assembly.Load(processed);
		PatchMapping[assembly] = Path.Combine(filePath, fileName);
		Console.WriteLine($" Loading patched assembly '{fileName}' {(modifiers != 0 || members != 0 ? $"[{modifiers:n0} {(members == 1 ? "mod" : "mods")}, {members:n0} {(members == 1 ? "fld" : "flds")}]" : string.Empty)}");
	}

	public void Dispose()
	{
		readerParameters = null;
		assembly?.Dispose();
		assembly = null;
	}

	public void Publicize()
	{
		if (assembly == null)
		{
			throw new Exception($"Loaded assembly is null: {GetFullPath()}");
		}

		foreach (var type in assembly.MainModule.Types)
		{
			Publicize(type);
		}

		RaiseOverrideAccess(assembly);
	}

	private static int RaiseOverrideAccess(TypeDefinition type)
	{
		var raised = 0;
		foreach (var method in type.Methods)
		{
			if (!method.IsVirtual || method.IsNewSlot || method.IsPublic)
			{
				continue;
			}

			MethodDefinition baseMethod = null;
			try
			{
				var baseType = type.BaseType?.Resolve();
				while (baseType != null && baseMethod == null)
				{
					baseMethod = baseType.Methods.FirstOrDefault(x => x.IsVirtual && x.Name == method.Name && x.Parameters.Count == method.Parameters.Count
						&& x.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(method.Parameters.Select(p => p.ParameterType.FullName)));
					baseType = baseType.BaseType?.Resolve();
				}
			}
			catch
			{
			}

			if (baseMethod != null && WillBePublic(baseMethod))
			{
				method.IsPublic = true;
				raised++;
			}
		}

		return raised;
	}

	public static int RaiseOverrideAccess(AssemblyDefinition assembly)
	{
		var raised = 0;
		foreach (var type in assembly.MainModule.GetTypes())
		{
			raised += RaiseOverrideAccess(type);
		}

		return raised;
	}

	public static bool WillBePublic(MethodDefinition method)
	{
		if (method.IsPublic)
		{
			return true;
		}

		var file = method.Module.Assembly.Name.Name + ".dll";
		if (!Config.Singleton.Publicizer.PublicizedAssemblies.Any(x => file.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}

		for (var type = method.DeclaringType; type != null; type = type.DeclaringType)
		{
			if (Config.Singleton.Publicizer.IsMemberIgnored(type.Name))
			{
				return false;
			}
		}

		return !Config.Singleton.Publicizer.IsMemberIgnored($"{method.DeclaringType.Name}.{method.Name}");
	}

	private static void Publicize(TypeDefinition type)
	{
		try
		{
			if (Config.Singleton.Publicizer.IsMemberIgnored(type.Name))
			{
				return;
			}

			if (type.IsNested)
				type.IsNestedPublic = true;
			else type.IsPublic = true;

			foreach (var method in type.Methods)
			{
				if (Config.Singleton.Publicizer.IsMemberIgnored($"{type.Name}.{method.Name}"))
				{
					continue;
				}

				method.IsPublic = true;
			}

			foreach (var field in type.Fields)
			{
				if (Config.Singleton.Publicizer.IsMemberIgnored($"{type.Name}.{field.Name}"))
				{
					continue;
				}

				var hasEvent = false;
				foreach (var ev in type.Events)
				{
					if (ev.Name != field.Name) continue;
					hasEvent = true;
					break;
				}

				if (hasEvent) continue;

				var hasSerializeFieldAttribute = false;
				foreach (var attribute in field.CustomAttributes)
				{
					if (attribute.AttributeType.FullName is not ("UnityEngine.SerializeField" or "Ferrite.SerializeField")) continue;
					hasSerializeFieldAttribute = true;
					break;
				}

				if (!field.IsPublic && !hasSerializeFieldAttribute)
					field.IsNotSerialized = true;

				field.IsPublic = true;
			}

			foreach (var property in type.Properties)
			{
				if (property.GetMethod != null)
					property.GetMethod.IsPublic = true;
				if (property.SetMethod != null)
					property.SetMethod.IsPublic = true;
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine(ex.Message);
			throw ex;
		}

		foreach (var subtype in type.NestedTypes)
			Publicize(subtype);
	}
}
