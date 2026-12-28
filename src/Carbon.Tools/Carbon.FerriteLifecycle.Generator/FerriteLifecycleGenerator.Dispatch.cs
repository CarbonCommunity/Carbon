#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Carbon.FerriteLifecycle;

public sealed partial class FerriteLifecycleGenerator
{
	private static readonly SpecialType[] NumericSpecialTypes =
	[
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
	];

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

	private static List<TypeLevel>? CollectLevels(INamedTypeSymbol type, INamedTypeSymbol monoBehaviour, Dictionary<IMethodSymbol, ITypeSymbol> targets, Compilation compilation, out string? failureReason)
	{
		failureReason = null;
		var levels = new List<TypeLevel>();
		for (var current = type; current != null && !SymbolEqualityComparer.Default.Equals(current, monoBehaviour); current = current.BaseType)
		{
			if (current.TypeKind != TypeKind.Class)
			{
				failureReason = "base type '" + current.ToDisplayString() + "' is not a class";
				return null;
			}

			var levelIssue = DescribeInaccessibleType(current, compilation);
			if (levelIssue != null)
			{
				failureReason = "base type '" + current.ToDisplayString() + "' cannot be used: " + levelIssue;
				return null;
			}

			var declared = new List<IMethodSymbol>();
			foreach (var member in current.GetMembers())
			{
				if (member is not IMethodSymbol method)
				{
					continue;
				}

				if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, current))
				{
					continue;
				}

				if (method.MethodKind != MethodKind.Ordinary
					|| method.IsStatic
					|| method.IsGenericMethod
					|| (method.IsPartialDefinition && method.PartialImplementationPart == null))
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

	private static string? FindUnsupportedDispatchSignature(List<TypeLevel> levels, Compilation compilation)
	{
		var issues = new List<string>();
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

				if (CanUseAccessor(method, compilation))
				{
					continue;
				}

				var issue = DescribeUnsupportedDispatchSignature(method, compilation);
				if (!issues.Contains(issue))
				{
					issues.Add(issue);
				}
			}
		}

		return issues.Count == 0
			? null
			: "a dispatch signature cannot be emitted safely: " + string.Join("; ", issues);
	}

	private static string DescribeUnsupportedDispatchSignature(IMethodSymbol method, Compilation compilation)
	{
		var signature = new StringBuilder();
		signature.Append(method.ContainingType.ToDisplayString()).Append('.').Append(method.Name).Append('(');
		for (var i = 0; i < method.Parameters.Length; i++)
		{
			if (i > 0)
			{
				signature.Append(", ");
			}

			signature.Append(method.Parameters[i].Type.ToDisplayString());
		}

		signature.Append(')');
		var returnIssue = DescribeInaccessibleType(method.ReturnType, compilation);
		if (returnIssue != null)
		{
			return "method '" + signature + "' has return " + returnIssue;
		}

		foreach (var parameter in method.Parameters)
		{
			var parameterIssue = DescribeInaccessibleType(parameter.Type, compilation);
			if (parameterIssue != null)
			{
				return "method '" + signature + "' has parameter '" + parameter.Name + "' of " + parameterIssue;
			}
		}

		return "method '" + signature + "' cannot be called through UnsafeAccessor";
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
			var found = false;
			foreach (var method in level.Declared)
			{
				if (method.Name != name)
				{
					continue;
				}

				found = true;
				if (method.Parameters.Length == 1
					&& method.ReturnsVoid
					&& MatchesType(method.Parameters[0].Type, expectedType)
					&& CanUseAccessor(method, compilation))
				{
					return method;
				}
			}

			if (!found)
			{
				continue;
			}

			foreach (var method in level.Declared)
			{
				if (method.Name == name && method.Parameters.Length == 0 && method.ReturnsVoid && CanUseAccessor(method, compilation))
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

		var count = methods.Count;
		var parameterTypes = new ITypeSymbol?[count];
		for (var i = 0; i < count; i++)
		{
			parameterTypes[i] = ParameterType(methods[i]);
		}

		var moreSpecific = new bool[count, count];
		var dominated = new int[count];
		for (var i = 0; i < count; i++)
		{
			for (var j = 0; j < count; j++)
			{
				if (i != j && MoreSpecific(parameterTypes[i], parameterTypes[j], compilation))
				{
					moreSpecific[i, j] = true;
					dominated[j]++;
				}
			}
		}

		var removed = new bool[count];
		var result = new List<IMethodSymbol>(count);
		for (var step = 0; step < count; step++)
		{
			var index = -1;
			for (var j = 0; j < count; j++)
			{
				if (!removed[j] && dominated[j] == 0)
				{
					index = j;
					break;
				}
			}

			if (index < 0)
			{
				for (var j = 0; j < count; j++)
				{
					if (!removed[j])
					{
						index = j;
						break;
					}
				}
			}

			removed[index] = true;
			result.Add(methods[index]);
			for (var j = 0; j < count; j++)
			{
				if (!removed[j] && moreSpecific[index, j])
				{
					dominated[j]--;
				}
			}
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

		foreach (var implementedInterface in a.AllInterfaces)
		{
			if (SymbolEqualityComparer.Default.Equals(implementedInterface, b))
			{
				return true;
			}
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
		return type switch
		{
			SpecialType.System_Char => "char",
			SpecialType.System_SByte => "sbyte",
			SpecialType.System_Byte => "byte",
			SpecialType.System_Int16 => "short",
			SpecialType.System_UInt16 => "ushort",
			SpecialType.System_Int32 => "int",
			SpecialType.System_UInt32 => "uint",
			SpecialType.System_Int64 => "long",
			SpecialType.System_UInt64 => "ulong",
			SpecialType.System_Single => "float",
			SpecialType.System_Double => "double",
			_ => null,
		};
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
		return to switch
		{
			7 => from == 5 || from == 6,
			8 => from == 4 || from == 6,
			4 => from == 6 || from == 8,
			9 => (uint)(from - 4) <= 4u,
			10 => from == 4 || from == 6 || from == 8,
			11 => (uint)(from - 4) <= 6u,
			12 => from == 4 || from == 6 || from == 8 || from == 10,
			13 => (uint)(from - 4) <= 8u,
			14 => (uint)(from - 4) <= 9u,
			_ => false,
		};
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
