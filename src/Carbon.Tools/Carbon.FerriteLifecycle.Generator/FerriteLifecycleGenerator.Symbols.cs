#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Carbon.FerriteLifecycle;

public sealed partial class FerriteLifecycleGenerator
{
	private static readonly Dictionary<string, ScriptMessages> NoArgumentLifecycle = new(StringComparer.Ordinal)
	{
		["Awake"] = ScriptMessages.Awake,
		["OnEnable"] = ScriptMessages.OnEnable,
		["OnDisable"] = ScriptMessages.OnDisable,
		["OnDestroy"] = ScriptMessages.OnDestroy,
		["OnApplicationQuit"] = ScriptMessages.OnApplicationQuit,
		["OnBeforeTransformParentChanged"] = ScriptMessages.OnBeforeTransformParentChanged,
		["OnTransformParentChanged"] = ScriptMessages.OnTransformParentChanged,
		["OnTransformChildrenChanged"] = ScriptMessages.OnTransformChildrenChanged
	};

	private static readonly Dictionary<string, (ScriptMessages Message, string ParameterType)> ObjectArgumentLifecycle = new(StringComparer.Ordinal)
	{
		["OnCollisionEnter"] = (ScriptMessages.OnCollisionEnter, "Ferrite.Collision"),
		["OnCollisionStay"] = (ScriptMessages.OnCollisionStay, "Ferrite.Collision"),
		["OnCollisionExit"] = (ScriptMessages.OnCollisionExit, "Ferrite.Collision"),
		["OnTriggerEnter"] = (ScriptMessages.OnTriggerEnter, "Ferrite.Collider"),
		["OnTriggerStay"] = (ScriptMessages.OnTriggerStay, "Ferrite.Collider"),
		["OnTriggerExit"] = (ScriptMessages.OnTriggerExit, "Ferrite.Collider"),
		["OnJointBreak"] = (ScriptMessages.OnJointBreak, "System.Single")
	};

	private static bool IsObsoleteError(ISymbol symbol)
	{
		for (var current = symbol; current != null; current = current.ContainingType)
		{
			foreach (var attribute in current.GetAttributes())
			{
				var attributeClass = attribute.AttributeClass;
				if (attributeClass is not { Name: "ObsoleteAttribute" }
					|| attributeClass.ContainingNamespace is not { Name: "System" } attributeNamespace
					|| attributeNamespace.ContainingNamespace?.IsGlobalNamespace != true)
				{
					continue;
				}

				if (attribute.ConstructorArguments.Length == 2
					&& attribute.ConstructorArguments[1].Value is bool isError
					&& isError)
				{
					return true;
				}

				if (attribute.ConstructorArguments.Length >= 3
					&& attribute.ConstructorArguments[2].Value is string constructorDiagnosticId
					&& constructorDiagnosticId.Length > 0)
				{
					return true;
				}

				foreach (var namedArgument in attribute.NamedArguments)
				{
					if (namedArgument.Key == "DiagnosticId"
						&& namedArgument.Value.Value is string namedDiagnosticId
						&& namedDiagnosticId.Length > 0)
					{
						return true;
					}
				}
			}
		}

		return false;
	}

	private static bool IsExperimental(ISymbol symbol)
	{
		for (var current = symbol; current != null; current = current.ContainingType)
		{
			foreach (var attribute in current.GetAttributes())
			{
				var attributeClass = attribute.AttributeClass;
				if (attributeClass is not { Name: "ExperimentalAttribute" }
					|| attributeClass.ContainingNamespace is not
					{
						Name: "CodeAnalysis",
						ContainingNamespace: { Name: "Diagnostics", ContainingNamespace: { Name: "System" } system }
					}
					|| system.ContainingNamespace?.IsGlobalNamespace != true)
				{
					continue;
				}

				return true;
			}
		}

		return false;
	}

	private static int GetExecutionOrder(INamedTypeSymbol type, INamedTypeSymbol? attributeType)
	{
		if (attributeType == null)
		{
			return 0;
		}

		for (var current = type; current != null; current = current.BaseType)
		{
			foreach (var attribute in current.GetAttributes())
			{
				if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType)
					&& attribute.ConstructorArguments.Length == 1
					&& attribute.ConstructorArguments[0].Value is int order)
				{
					return order;
				}
			}
		}

		return 0;
	}

	private static bool HasDisallowMultiple(INamedTypeSymbol type, INamedTypeSymbol? attributeType)
	{
		if (attributeType == null)
		{
			return false;
		}

		foreach (var attribute in type.GetAttributes())
		{
			if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
			{
				return true;
			}
		}

		return false;
	}

	private static bool HasRequiredMembers(INamedTypeSymbol type)
	{
		for (var current = type; current != null; current = current.BaseType)
		{
			foreach (var member in current.GetMembers())
			{
				if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
				{
					return true;
				}
			}
		}

		return false;
	}

	private static List<ITypeSymbol> GetRequiredComponents(INamedTypeSymbol type, INamedTypeSymbol? attributeType)
	{
		var required = new List<ITypeSymbol>();
		if (attributeType == null)
		{
			return required;
		}

		for (var current = type; current != null; current = current.BaseType)
		{
			foreach (var attribute in current.GetAttributes())
			{
				if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
				{
					continue;
				}

				foreach (var argument in attribute.ConstructorArguments)
				{
					if (argument.Kind == TypedConstantKind.Type && argument.Value is ITypeSymbol component)
					{
						required.Add(component);
					}
				}
			}
		}

		return required;
	}

	private static bool IsFileLocal(INamedTypeSymbol type)
	{
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsFileLocal)
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsAccessible(ITypeSymbol type, Compilation compilation)
	{
		return DescribeInaccessibleType(type, compilation) == null;
	}

	private static string? DescribeInaccessibleType(ITypeSymbol type, Compilation compilation)
	{
		switch (type)
		{
			case ITypeParameterSymbol typeParameter:
				return "type parameter '" + typeParameter.Name + "'";
			case IArrayTypeSymbol array:
				var elementIssue = DescribeInaccessibleType(array.ElementType, compilation);
				return elementIssue == null ? null : "array of " + elementIssue;
			case IPointerTypeSymbol _:
				return "pointer type '" + type.ToDisplayString() + "'";
			case IFunctionPointerTypeSymbol _:
				return "function pointer type '" + type.ToDisplayString() + "'";
			case INamedTypeSymbol named:
				if (named.TypeKind == TypeKind.Error)
				{
					return "unresolved type '" + named.ToDisplayString() + "'";
				}

				if (named.IsRefLikeType)
				{
					return "ref-like type '" + named.ToDisplayString() + "'";
				}

				if (IsObsoleteError(named))
				{
					return "obsolete-as-error type '" + named.ToDisplayString() + "' (or a type with a custom ObsoleteAttribute.DiagnosticId)";
				}

				if (IsExperimental(named))
				{
					return "experimental type '" + named.ToDisplayString() + "'";
				}

				if (!compilation.IsSymbolAccessibleWithin(named, compilation.Assembly))
				{
					return "inaccessible type '" + named.ToDisplayString() + "' (" + DescribeDeclaredAccessibility(named) + ")";
				}

				foreach (var typeArgument in named.TypeArguments)
				{
					var argumentIssue = DescribeInaccessibleType(typeArgument, compilation);
					if (argumentIssue != null)
					{
						return "type '" + named.ToDisplayString() + "' with " + argumentIssue;
					}
				}

				return null;
			default:
				return null;
		}
	}

	private static string DescribeDeclaredAccessibility(INamedTypeSymbol named)
	{
		var accessibility = named.DeclaredAccessibility switch
		{
			Accessibility.Private => "private",
			Accessibility.Protected => "protected",
			Accessibility.ProtectedAndInternal => "private protected",
			Accessibility.ProtectedOrInternal => "protected internal",
			Accessibility.Internal => "internal",
			Accessibility.Public => "public",
			_ => "unknown accessibility"
		};
		if (named.ContainingType != null)
		{
			return accessibility + " nested type in '" + named.ContainingType.ToDisplayString() + "'; make it public or internal to allow generated tables";
		}

		return accessibility + " type in assembly '" + (named.ContainingAssembly?.Name ?? "<unknown>") + "'; make it public to allow generated tables";
	}

	private static bool DerivesFrom(ITypeSymbol type, INamedTypeSymbol baseType)
	{
		for (var current = type.BaseType; current != null; current = current.BaseType)
		{
			if (SymbolEqualityComparer.Default.Equals(current, baseType))
			{
				return true;
			}
		}

		return false;
	}

	private static bool HasAnyTypeParameters(INamedTypeSymbol type)
	{
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsGenericType)
			{
				return true;
			}
		}

		return false;
	}

	private static bool HasAnyTypeArguments(INamedTypeSymbol type)
	{
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsGenericType)
			{
				return true;
			}
		}

		return false;
	}

	private static List<ITypeParameterSymbol> GetAllTypeParameters(INamedTypeSymbol type)
	{
		var parameters = new List<ITypeParameterSymbol>();
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsGenericType)
			{
				parameters.InsertRange(0, current.TypeParameters);
			}
		}

		return parameters;
	}

	private static List<ITypeSymbol> GetAllTypeArguments(INamedTypeSymbol type)
	{
		var arguments = new List<ITypeSymbol>();
		for (var current = type; current != null; current = current.ContainingType)
		{
			if (current.IsGenericType)
			{
				arguments.InsertRange(0, current.TypeArguments);
			}
		}

		return arguments;
	}

	private static string TypeName(ITypeSymbol type)
	{
		return TypeName(type, null);
	}

	private static string CachedTypeName(ITypeSymbol type, Dictionary<ITypeSymbol, string> cache)
	{
		if (cache.TryGetValue(type, out var name))
		{
			return name;
		}

		name = TypeName(type);
		cache[type] = name;
		return name;
	}

	private static string TypeName(ITypeSymbol type, Dictionary<ITypeParameterSymbol, string>? renames)
	{
		if (type is IDynamicTypeSymbol)
		{
			return "object";
		}

		if (type is INamedTypeSymbol tuple && tuple.IsTupleType)
		{
			return NamedTypeName(tuple, renames);
		}

		if (renames != null && renames.Count > 0)
		{
			if (type is ITypeParameterSymbol typeParameter && renames.TryGetValue(typeParameter, out var mapped))
			{
				return mapped;
			}

			if (type is IArrayTypeSymbol array)
			{
				return TypeName(array.ElementType, renames) + "[" + new string(',', array.Rank - 1) + "]";
			}

			if (type is INamedTypeSymbol named)
			{
				return NamedTypeName(named, renames);
			}
		}

		return type.ToDisplayString(FullyQualified);
	}

	private static string PatternTypeName(ITypeSymbol type, Dictionary<ITypeSymbol, string> cache)
	{
		if (type is IArrayTypeSymbol array)
		{
			return PatternArrayElementTypeName(array.ElementType, cache)
				+ "[" + new string(',', array.Rank - 1) + "]";
		}

		if (type is INamedTypeSymbol named)
		{
			if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
				&& named.TypeArguments.Length == 1)
			{
				return PatternTypeName(named.TypeArguments[0], cache);
			}

			if (named.IsTupleType)
			{
				return NamedTypeName(named, null);
			}
		}

		return CachedTypeName(type, cache);
	}

	private static string PatternArrayElementTypeName(ITypeSymbol type, Dictionary<ITypeSymbol, string> cache)
	{
		if (type is IArrayTypeSymbol)
		{
			return PatternTypeName(type, cache);
		}

		if (type is INamedTypeSymbol named
			&& (named.IsTupleType || named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
		{
			return NamedTypeName(named, null);
		}

		return CachedTypeName(type, cache);
	}

	private static string NamedTypeName(INamedTypeSymbol named, Dictionary<ITypeParameterSymbol, string>? renames)
	{
		if (named.TypeKind == TypeKind.Error || (named.SpecialType != SpecialType.None && named.TypeArguments.Length == 0))
		{
			return named.ToDisplayString(FullyQualified);
		}

		var chain = new List<INamedTypeSymbol>();
		for (var current = named; current != null; current = current.ContainingType)
		{
			chain.Add(current);
		}

		chain.Reverse();
		var builder = new StringBuilder("global::");
		var outer = chain[0];
		if (outer.ContainingNamespace != null && !outer.ContainingNamespace.IsGlobalNamespace)
		{
			builder.Append(outer.ContainingNamespace.ToDisplayString()).Append('.');
		}

		for (var i = 0; i < chain.Count; i++)
		{
			if (i > 0)
			{
				builder.Append('.');
			}

			var part = chain[i];
			builder.Append(EscapeIdentifier(part.Name));
			if (part.TypeArguments.Length > 0)
			{
				builder.Append('<').Append(string.Join(", ", part.TypeArguments.Select(x => TypeName(x, renames)))).Append('>');
			}
		}

		return builder.ToString();
	}

	private static void AppendConstraints(StringBuilder source, ITypeParameterSymbol parameter, Dictionary<ITypeParameterSymbol, string>? renames, Dictionary<ITypeSymbol, string> typeNames)
	{
		var constraints = new List<string>();
		if (parameter.HasUnmanagedTypeConstraint)
		{
			constraints.Add("unmanaged");
		}
		else if (parameter.HasValueTypeConstraint)
		{
			constraints.Add("struct");
		}
		else if (parameter.HasReferenceTypeConstraint)
		{
			constraints.Add("class");
		}

		if (parameter.HasNotNullConstraint && !parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint)
		{
			constraints.Add("notnull");
		}

		foreach (var type in parameter.ConstraintTypes)
		{
			constraints.Add(renames != null && renames.Count > 0 ? TypeName(type, renames) : CachedTypeName(type, typeNames));
		}

		if (parameter.HasConstructorConstraint && !parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint)
		{
			constraints.Add("new()");
		}

		if (constraints.Count > 0)
		{
			var name = renames != null && renames.TryGetValue(parameter, out var mapped) ? mapped : parameter.Name;
			source.Append("\t\t\twhere ").Append(name).Append(" : ").AppendLine(string.Join(", ", constraints));
		}
	}

	private static string SafeName(string typeName)
	{
		var name = new StringBuilder(typeName.Length + 16);
		name.Append("S_");
		foreach (var character in typeName)
		{
			if (char.IsLetterOrDigit(character))
			{
				name.Append(character);
			}
			else if (character == '_')
			{
				name.Append("__");
			}
			else if (character == '.')
			{
				name.Append("_d");
			}
			else if (character == ':')
			{
				name.Append("_c");
			}
			else
			{
				name.Append("_x").Append(((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)).Append('_');
			}
		}

		return name.ToString();
	}

	private static string Escape(string value)
	{
		return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	private static string EscapeIdentifier(string value)
	{
		return SyntaxFacts.GetKeywordKind(value) == SyntaxKind.None ? value : "@" + value;
	}
}
