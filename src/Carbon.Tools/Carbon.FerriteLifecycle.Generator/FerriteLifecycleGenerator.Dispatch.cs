#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Carbon.FerriteLifecycle;

public sealed partial class FerriteLifecycleGenerator
{
	private static readonly SpecialType[] NumericSpecialTypes =
	{
		SpecialType.System_Char,
		SpecialType.System_SByte,
		SpecialType.System_Byte,
		SpecialType.System_Int16,
		SpecialType.System_UInt16,
		SpecialType.System_Int32,
		SpecialType.System_UInt32,
		SpecialType.System_Int64,
		SpecialType.System_UInt64,
		SpecialType.System_Single,
		SpecialType.System_Double
	};

	private sealed class TypeLevel
	{
		public INamedTypeSymbol Type = null!;
		public List<IMethodSymbol> Declared = null!;
	}

	private sealed class DispatchGroup
	{
		public string Name = string.Empty;
		public IMethodSymbol First = null!;
		public List<IMethodSymbol> Candidates = null!;
	}

	private static List<TypeLevel> CollectLevels(INamedTypeSymbol type, INamedTypeSymbol monoBehaviour, Dictionary<IMethodSymbol, ITypeSymbol> targets, Compilation compilation)
	{
		var levels = new List<TypeLevel>();
		for (var current = type; current != null && !SymbolEqualityComparer.Default.Equals(current, monoBehaviour); current = current.BaseType)
		{
			if (current.TypeKind != TypeKind.Class || !IsAccessible(current, compilation))
			{
				continue;
			}

			var declared = new List<IMethodSymbol>();
			foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
			{
				if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, current))
				{
					continue;
				}

				if (method.MethodKind != MethodKind.Ordinary
				    || method.IsStatic
				    || method.IsGenericMethod)
				{
					continue;
				}

				if (method.Name.Length > 0 && method.Name[0] == '<')
				{
					continue;
				}

				declared.Add(method);
				targets[method] = current;
			}

			levels.Add(new TypeLevel { Type = current, Declared = declared });
		}

		return levels;
	}

	private static bool HasUnsupportedDispatchSignatures(INamedTypeSymbol type, INamedTypeSymbol monoBehaviour, Compilation compilation)
	{
		var targets = new Dictionary<IMethodSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
		var levels = CollectLevels(type, monoBehaviour, targets, compilation);
		foreach (var level in levels)
		{
			foreach (var method in level.Declared)
			{
				if (method.Parameters.Length > 1)
				{
					continue;
				}

				if (method.Parameters.Length == 1 && method.Parameters[0].RefKind != RefKind.None)
				{
					continue;
				}

				if (!CanUseAccessor(method, compilation))
				{
					return true;
				}
			}
		}

		return false;
	}

	private static IMethodSymbol? FindNoArgument(List<TypeLevel> levels, string name)
	{
		foreach (var level in levels)
		{
			foreach (var method in level.Declared)
			{
				if (method.Name == name && method.Parameters.Length == 0)
				{
					return method;
				}
			}
		}

		return null;
	}

	private static bool HasFlagMethod(List<TypeLevel> levels, string name, bool requireZeroArguments)
	{
		foreach (var level in levels)
		{
			foreach (var method in level.Declared)
			{
				if (method.Name == name && (!requireZeroArguments || method.Parameters.Length == 0))
				{
					return true;
				}
			}
		}

		return false;
	}

	private static IMethodSymbol? FindArgumentEvent(List<TypeLevel> levels, string name, string expectedType, Compilation compilation)
	{
		foreach (var level in levels)
		{
			var named = level.Declared.Where(x => x.Name == name).ToList();
			if (named.Count == 0)
			{
				continue;
			}

			foreach (var method in named)
			{
				if (method.Parameters.Length == 1
				    && method.ReturnsVoid
				    && MatchesType(method.Parameters[0].Type, expectedType)
				    && CanUseAccessor(method, compilation))
				{
					return method;
				}
			}

			foreach (var method in named)
			{
				if (method.Parameters.Length == 0 && method.ReturnsVoid && CanUseAccessor(method, compilation))
				{
					return method;
				}
			}

			return null;
		}

		return null;
	}

	private static bool MatchesType(ITypeSymbol type, string expected)
	{
		if (expected == "System.Single")
		{
			return type.SpecialType == SpecialType.System_Single;
		}

		return type.ToDisplayString() == expected;
	}

	private static List<IMethodSymbol> SortOverloads(List<IMethodSymbol> methods, Compilation compilation)
	{
		if (methods.Count < 2)
		{
			return methods;
		}

		var remaining = new List<IMethodSymbol>(methods);
		var result = new List<IMethodSymbol>(methods.Count);
		while (remaining.Count > 0)
		{
			var index = 0;
			for (var j = 0; j < remaining.Count; j++)
			{
				var parameter = ParameterType(remaining[j]);
				var moreSpecific = false;
				for (var k = 0; k < remaining.Count; k++)
				{
					if (k != j && MoreSpecific(ParameterType(remaining[k]), parameter, compilation))
					{
						moreSpecific = true;
						break;
					}
				}

				if (!moreSpecific)
				{
					index = j;
					break;
				}
			}

			result.Add(remaining[index]);
			remaining.RemoveAt(index);
		}

		return result;
	}

	private static ITypeSymbol? ParameterType(IMethodSymbol method)
	{
		return method.Parameters.Length == 1 ? method.Parameters[0].Type : null;
	}

	private static bool MoreSpecific(ITypeSymbol? a, ITypeSymbol? b, Compilation compilation)
	{
		if (a == null || b == null || SymbolEqualityComparer.Default.Equals(a, b))
		{
			return false;
		}

		if (!IsAssignableTo(a, b, compilation))
		{
			return IsNumeric(a) && IsNumeric(b)
				&& TryGetTypeCode(a.SpecialType, out var from)
				&& TryGetTypeCode(b.SpecialType, out var to)
				&& Widens(from, to);
		}

		return true;
	}

	private static bool IsAssignableTo(ITypeSymbol a, ITypeSymbol b, Compilation compilation)
	{
		if (SymbolEqualityComparer.Default.Equals(a, b) || b.SpecialType == SpecialType.System_Object)
		{
			return true;
		}

		for (var current = a.BaseType; current != null; current = current.BaseType)
		{
			if (SymbolEqualityComparer.Default.Equals(current, b))
			{
				return true;
			}
		}

		if (a.AllInterfaces.Any(x => SymbolEqualityComparer.Default.Equals(x, b)))
		{
			return true;
		}

		if (a is ITypeParameterSymbol || b is ITypeParameterSymbol)
		{
			return false;
		}

		if (compilation is CSharpCompilation csharp)
		{
			var conversion = csharp.ClassifyConversion(a, b);
			return conversion.IsImplicit
				&& !conversion.IsUserDefined
				&& (conversion.IsReference || conversion.IsBoxing || conversion.IsNullable);
		}

		return false;
	}

	private static bool IsNumeric(ITypeSymbol type)
	{
		return TryGetTypeCode(type.SpecialType, out _);
	}

	private static string? KeywordFor(SpecialType type)
	{
		switch (type)
		{
			case SpecialType.System_Char: return "char";
			case SpecialType.System_SByte: return "sbyte";
			case SpecialType.System_Byte: return "byte";
			case SpecialType.System_Int16: return "short";
			case SpecialType.System_UInt16: return "ushort";
			case SpecialType.System_Int32: return "int";
			case SpecialType.System_UInt32: return "uint";
			case SpecialType.System_Int64: return "long";
			case SpecialType.System_UInt64: return "ulong";
			case SpecialType.System_Single: return "float";
			case SpecialType.System_Double: return "double";
			default: return null;
		}
	}

	private static bool TryGetTypeCode(SpecialType type, out int code)
	{
		switch (type)
		{
			case SpecialType.System_Char: code = 4; return true;
			case SpecialType.System_SByte: code = 5; return true;
			case SpecialType.System_Byte: code = 6; return true;
			case SpecialType.System_Int16: code = 7; return true;
			case SpecialType.System_UInt16: code = 8; return true;
			case SpecialType.System_Int32: code = 9; return true;
			case SpecialType.System_UInt32: code = 10; return true;
			case SpecialType.System_Int64: code = 11; return true;
			case SpecialType.System_UInt64: code = 12; return true;
			case SpecialType.System_Single: code = 13; return true;
			case SpecialType.System_Double: code = 14; return true;
			default: code = 0; return false;
		}
	}

	private static bool Widens(int from, int to)
	{
		switch (to)
		{
			case 7: return from == 5 || from == 6;
			case 8: return from == 4 || from == 6;
			case 4: return from == 6 || from == 8;
			case 9: return (uint)(from - 4) <= 4u;
			case 10: return from == 4 || from == 6 || from == 8;
			case 11: return (uint)(from - 4) <= 6u;
			case 12: return from == 4 || from == 6 || from == 8 || from == 10;
			case 13: return (uint)(from - 4) <= 8u;
			case 14: return (uint)(from - 4) <= 9u;
			default: return false;
		}
	}

	[Flags]
	private enum ScriptMessages : uint
	{
		None = 0,
		Awake = 1,
		OnEnable = 2,
		Start = 4,
		StartRoutine = 8,
		FixedUpdate = 0x10,
		Update = 0x20,
		LateUpdate = 0x40,
		OnDisable = 0x80,
		OnDestroy = 0x100,
		OnApplicationQuit = 0x200,
		OnBeforeTransformParentChanged = 0x400,
		OnTransformParentChanged = 0x800,
		OnTransformChildrenChanged = 0x1000,
		OnCollisionEnter = 0x2000,
		OnCollisionStay = 0x4000,
		OnCollisionExit = 0x8000,
		OnTriggerEnter = 0x10000,
		OnTriggerStay = 0x20000,
		OnTriggerExit = 0x40000,
		OnJointBreak = 0x80000,
		OnApplicationFocus = 0x100000,
		OnBecameVisible = 0x200000,
		OnBecameInvisible = 0x400000,
		OnAnimatorMove = 0x800000
	}
}
