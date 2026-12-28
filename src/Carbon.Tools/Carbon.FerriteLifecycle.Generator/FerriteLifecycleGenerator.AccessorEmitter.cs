#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Carbon.FerriteLifecycle;

public sealed partial class FerriteLifecycleGenerator
{
	private static void EmitUpdateOverride(StringBuilder source, string methodName, IMethodSymbol? method, Dictionary<IMethodSymbol, AccessorInfo> accessors, Dictionary<ITypeSymbol, string> typeNames)
	{
		if (method == null)
		{
			return;
		}

		source.Append("\t\tpublic override void ").Append(methodName).AppendLine("(MonoBehaviour target)");
		source.AppendLine("\t\t{");
		source.Append("\t\t\t").Append(CallExpression(method, accessors, null, false, null, typeNames)).AppendLine(";");
		source.AppendLine("\t\t}");
		source.AppendLine();
	}

	private static void EmitAccessor(StringBuilder source, IMethodSymbol method, string accessor, string targetType, IMethodSymbol signatureMethod, Dictionary<ITypeParameterSymbol, string>? renames, Dictionary<ITypeSymbol, string> typeNames)
	{
		string returnType;
		if (signatureMethod.ReturnsVoid)
		{
			returnType = "void";
		}
		else
		{
			var typeName = renames != null && renames.Count > 0
				? TypeName(signatureMethod.ReturnType, renames)
				: CachedTypeName(signatureMethod.ReturnType, typeNames);
			returnType = signatureMethod.ReturnsByRef
				? "ref " + typeName
				: signatureMethod.ReturnsByRefReadonly ? "ref readonly " + typeName : typeName;
		}

		source.Append("\t\t\t[UnsafeAccessor(UnsafeAccessorKind.Method, Name = \"")
			.Append(Escape(method.Name)).AppendLine("\")]");
		source.Append("\t\t\tpublic static extern ").Append(returnType).Append(' ').Append(accessor).Append('(')
			.Append(targetType).Append(" target");
		foreach (var parameter in signatureMethod.Parameters)
		{
			var parameterType = renames != null && renames.Count > 0
				? TypeName(parameter.Type, renames)
				: CachedTypeName(parameter.Type, typeNames);
			source.Append(", ").Append(parameterType).Append(" value");
		}
		source.AppendLine(");");
	}

	private static bool CanUseAccessor(IMethodSymbol? method, Compilation compilation)
	{
		if (method == null || method.Parameters.Any(x => x.RefKind != RefKind.None))
		{
			return false;
		}

		if (!IsAccessible(method.ReturnType, compilation))
		{
			return false;
		}

		return method.Parameters.All(x => IsAccessible(x.Type, compilation));
	}

	private static bool CanCallDirectly(IMethodSymbol method, Compilation compilation)
	{
		return method.MethodKind == MethodKind.Ordinary
			&& !method.IsStatic
			&& !method.IsGenericMethod
			&& !method.ReturnsByRef
			&& !method.ReturnsByRefReadonly
			&& !IsObsoleteError(method)
			&& !IsExperimental(method)
			&& compilation.IsSymbolAccessibleWithin(method, compilation.Assembly);
	}

	private static bool IsCoroutineReturn(IMethodSymbol? method, INamedTypeSymbol? iEnumerator)
	{
		return method != null
			&& !method.ReturnsByRef
			&& !method.ReturnsByRefReadonly
			&& IsEnumerator(method.ReturnType, iEnumerator);
	}

	private static bool IsEnumerator(ITypeSymbol? type, INamedTypeSymbol? iEnumerator)
	{
		if (type == null)
		{
			return false;
		}

		if (iEnumerator != null)
		{
			return SymbolEqualityComparer.Default.Equals(type, iEnumerator);
		}

		return type.ToDisplayString() == "System.Collections.IEnumerator";
	}

	private static string MessageExpression(ScriptMessages messages)
	{
		if (messages == ScriptMessages.None)
		{
			return "ScriptMessages.None";
		}

		return string.Join(" | ", messages.ToString().Split([", "], StringSplitOptions.RemoveEmptyEntries)
			.Select(x => "ScriptMessages." + x));
	}
}
