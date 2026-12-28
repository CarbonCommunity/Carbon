using System.Reflection.Emit;
using Facepunch;
using HarmonyLib;

namespace Carbon.Extensions;

public static class AccessToolsEx
{
	private static readonly char[] genericBrackets = ['<', '['];
	private static Dictionary<string, Type> searchCache = [];

	public static Type TypeByName(string name)
	{
		if (searchCache.TryGetValue(name, out Type type))
		{
			return type;
		}
		return searchCache[name] = ResolveType(name);
	}

	/// <summary>
	/// Resolves a type from its reflection or Cecil-style name.
	/// </summary>
	private static Type ResolveType(string name)
	{
		var reflectionName = name.Replace('/', '+');

		if (!IsConstructedGeneric(reflectionName))
		{
			return AccessTools.TypeByName(reflectionName);
		}

		return FindLoadedType(reflectionName) ?? ResolveConstructedGeneric(reflectionName);
	}

	private static bool IsConstructedGeneric(string name)
	{
		var arityIndex = name.IndexOf('`');
		return arityIndex >= 0 && name[^1] is ('>' or ']') && name.IndexOfAny(genericBrackets, arityIndex) >= 0;
	}

	private static Type FindLoadedType(string name)
	{
		var type = Type.GetType(name, throwOnError: false);
		if (type != null)
		{
			return type;
		}

		foreach (var assembly in AllAssemblies())
		{
			type = assembly.GetType(name, throwOnError: false);
			if (type != null)
			{
				return type;
			}
		}

		return null;
	}

	private static Type ResolveConstructedGeneric(string name)
	{
		name = name.Replace('[', '<').Replace(']', '>');

		var bracketIndex = name.IndexOf('<', name.IndexOf('`'));

		using var genericArgs = Pool.Get<PooledList<string>>();
		SplitGenericArguments(name.Substring(bracketIndex + 1, name.Length - bracketIndex - 2), genericArgs);

		var argTypes = genericArgs.Select(TypeByName).ToArray();
		if (argTypes.Any(x => x == null))
		{
			Logger.Warn("AccessTools.TypeByName: Failed to resolve one or more generic arguments for " + name);
			return null;
		}

		var genericDef = TypeByName(name[..bracketIndex]);
		if (genericDef == null)
		{
			Logger.Warn("AccessTools.TypeByName: Could not find generic type definition " + name[..bracketIndex]);
			return null;
		}

		if (!genericDef.IsGenericTypeDefinition)
		{
			genericDef = genericDef.GetGenericTypeDefinition();
		}

		try
		{
			return genericDef.MakeGenericType(argTypes);
		}
		catch (Exception ex)
		{
			Logger.Error("AccessTools.TypeByName: Failed to MakeGenericType for " + name + " - " + ex.Message);
			return null;
		}
	}

	private static void SplitGenericArguments(string value, List<string> output)
	{
		var depth = 0;
		var start = 0;

		for (var i = 0; i < value.Length; i++)
		{
			switch (value[i])
			{
				case '<':
					depth++;
					break;

				case '>':
					depth--;
					break;

				case ',' when depth == 0:
					output.Add(value[start..i].Trim());
					start = i + 1;
					break;
			}
		}

		output.Add(value[start..].Trim());
	}

	public static IEnumerable<Type> AllTypes()
	{
		return AllAssemblies().SelectMany((Assembly a) => GetTypesFromAssembly(a));
	}

	public static Type[] GetTypesFromAssembly(Assembly assembly)
	{
		try
		{
			return assembly.GetTypes();
		}
		catch (ReflectionTypeLoadException ex)
		{
			return ex.Types.Where((Type type) => (object)type != null).ToArray();
		}
	}

	public static IEnumerable<Assembly> AllAssemblies()
	{
		return from a in AppDomain.CurrentDomain.GetAssemblies()
			   where !a.FullName.StartsWith("Microsoft.VisualStudio")
			   select a;
	}

	public static IEnumerable<Type> GetConstraints(Type type)
	{
		// generics with only one type will be supported
		Type[] generics = type.GetGenericArguments();

		if (generics.Count() > 1)
			throw new Exception($"GetConstraints only supports generics with one type");

		Type generic = generics.First();
		return generic.GetGenericParameterConstraints();
	}

	public static IEnumerable<Type> MatchConstrains(IEnumerable<Type> constrains)
	{
		IEnumerable<Type> interfaces = constrains.Where(x => x.IsInterface);
		Type @base = constrains.Single(x => !x.IsInterface);

		var name = @base.Assembly.GetName().Name;

		return AllAssemblies()
			.Where(x => x == @base.Assembly || x.IsDynamic || x.GetReferencedAssemblies().Any(y => y.Name == name))
			.SelectMany(GetTypesFromAssembly)
			.Where(type => type.IsSubclassOf(@base) && type.GetInterfaces().Intersect(interfaces).Any());
	}

	public static MethodInfo FirstGenericMethod(Type type, string name, Type[] generics)
	{
		var method = type?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			.Where(x => x.Name == name && x.IsGenericMethodDefinition && x.GetGenericArguments().Length == generics.Length)
			.OrderBy(x => x.MetadataToken)
			.FirstOrDefault();

		return method?.MakeGenericMethod(generics);
	}

	public static CodeInstruction WithLabel(this CodeInstruction instruction, Label label)
	{
		instruction.labels.Add(label);
		return instruction;
	}
}
