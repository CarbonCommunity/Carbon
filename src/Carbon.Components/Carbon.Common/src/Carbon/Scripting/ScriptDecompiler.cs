using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Documentation;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace Carbon.Jobs;

/// <summary>Turns something out of an assembly back into C#. Keeps assemblies it read, so let go of it when nobody asks anymore.</summary>
public sealed class ScriptDecompiler(IReadOnlyList<string> folders)
{
	/// <summary>Of a type with more methods than this only the outline is shown. All of BasePlayer takes long and nobody reads it.</summary>
	private const int MaxMethodsWithBody = 60;

	private readonly Dictionary<string, PEFile> files = new();

	/// <param name="read">Gives the bytes of the assembly with that name.</param>
	/// <returns>Null when it can't be found.</returns>
	public string Decompile(ScriptAnalysis.MetadataMember member, Func<string, byte[]> read)
	{
		lock (files)
		{
			if (!files.TryGetValue(member.Assembly, out var file))
			{
				if (read(member.Assembly) is not { } raw)
				{
					return null;
				}
				files[member.Assembly] = file = Create<PEFile>(member.Assembly, new MemoryStream(raw));
			}

			var settings = new DecompilerSettings(ICSharpCode.Decompiler.CSharp.LanguageVersion.Latest) { ThrowOnAssemblyResolveErrors = false };
			var resolver = Create<UniversalAssemblyResolver>(null, false, file.DetectTargetFrameworkId(), file.DetectRuntimePack());
			foreach (var folder in folders)
			{
				resolver.AddSearchDirectory(folder);
			}
			var typeSystem = new DecompilerTypeSystem(file, resolver, settings);
			if (typeSystem.MainModule.GetTypeDefinition(new FullTypeName(member.Type)) is not { } type)
			{
				return null;
			}

			IEntity entity = member.Id.StartsWith("T:", StringComparison.Ordinal) ? type : type.Members.FirstOrDefault(x => IdStringProvider.GetIdString(x) == member.Id);
			if (entity is null or ITypeDefinition)
			{
				settings.DecompileMemberBodies = type.Methods.Count() <= MaxMethodsWithBody;
				return new CSharpDecompiler(typeSystem, settings).DecompileTypeAsString(type.FullTypeName);
			}
			settings.UsingDeclarations = false;
			return DecompileMember(new CSharpDecompiler(typeSystem, settings), entity);
		}
	}

	// Rust has a System.Reflection.Metadata of its own, and on Mono the decompiler can end up with that one while Carbon has another.
	// Anything with a type from it in its signature then can't be called directly. These take the types the decompiler has.

	private static T Create<T>(params object[] arguments)
	{
		foreach (var constructor in typeof(T).GetConstructors())
		{
			var parameters = constructor.GetParameters();
			if (parameters.Length < arguments.Length
			    || !arguments.Select((x, i) => x == null || parameters[i].ParameterType.IsInstanceOfType(x)).All(x => x)
			    || !parameters.Skip(arguments.Length).All(x => x.ParameterType.IsEnum))
			{
				continue;
			}
			// What is left are options, and 0 is the default of each.
			return (T)constructor.Invoke([.. arguments, .. parameters.Skip(arguments.Length).Select(x => Enum.ToObject(x.ParameterType, 0))]);
		}
		throw new MissingMethodException(typeof(T).FullName, ".ctor");
	}

	private static string DecompileMember(CSharpDecompiler decompiler, IEntity entity)
	{
		var property = typeof(IEntity).GetProperty("MetadataToken")!;
		var tokens = Array.CreateInstance(property.PropertyType, 1);
		tokens.SetValue(property.GetValue(entity), 0);
		var method = typeof(CSharpDecompiler).GetMethod(nameof(CSharpDecompiler.DecompileAsString), [tokens.GetType()])!;
		try
		{
			return (string)method.Invoke(decompiler, [tokens]);
		}
		catch (TargetInvocationException ex) when (ex.InnerException != null)
		{
			throw ex.InnerException;
		}
	}
}
