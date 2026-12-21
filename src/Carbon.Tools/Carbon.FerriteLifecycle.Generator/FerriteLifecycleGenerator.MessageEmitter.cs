#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Carbon.FerriteLifecycle;

public sealed partial class FerriteLifecycleGenerator
{
	private static void EmitSendCase(StringBuilder source, string name, IMethodSymbol method, Dictionary<IMethodSymbol, AccessorInfo> accessors, INamedTypeSymbol? iEnumerator, Compilation compilation, Dictionary<ITypeSymbol, string> typeNames)
	{
		source.Append("\t\t\t\tcase \"").Append(Escape(name)).AppendLine("\":");
		source.AppendLine("\t\t\t\t{");
		var usable = CanUseAccessor(method, compilation);
		if (method.Parameters.Length == 0)
		{
			if (usable)
			{
				AppendCallStatement(source, "\t\t\t\t\t", method, accessors, null, false, iEnumerator, typeNames);
				source.AppendLine("\t\t\t\t\tcalled = true;");
			}
			source.AppendLine("\t\t\t\t\treturn true;");
		}
		else
		{
			if (usable)
			{
				var parameterType = PatternTypeName(method.Parameters[0].Type, typeNames);
				source.Append("\t\t\t\t\tif (value != null && value is ").Append(parameterType).AppendLine(" arg)");
				source.AppendLine("\t\t\t\t\t{");
				AppendCallStatement(source, "\t\t\t\t\t\t", method, accessors, "arg", false, iEnumerator, typeNames);
				source.AppendLine("\t\t\t\t\t\tcalled = true;");
				source.AppendLine("\t\t\t\t\t}");
			}
			source.AppendLine("\t\t\t\t\treturn true;");
		}
		source.AppendLine("\t\t\t\t}");
	}

	private static void EmitSendMessageCase(StringBuilder source, DispatchGroup group, Dictionary<IMethodSymbol, AccessorInfo> accessors, INamedTypeSymbol? iEnumerator, Compilation compilation, Dictionary<ITypeSymbol, string> typeNames)
	{
		source.Append("\t\t\t\tcase \"").Append(Escape(group.Name)).AppendLine("\":");
		source.AppendLine("\t\t\t\t{");
		var first = group.First;
		if (first.Parameters.Length == 0)
		{
			if (CanUseAccessor(first, compilation))
			{
				AppendCallStatement(source, "\t\t\t\t\t", first, accessors, null, true, iEnumerator, typeNames);
			}
			source.AppendLine("\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t}");
			return;
		}

		if (first.Parameters.Length > 1)
		{
			source.Append("\t\t\t\t\tScriptType.MessageArgumentCount(target, \"")
				.Append(Escape(group.Name)).Append("\", (value != null) ? 1 : 0, ").Append(first.Parameters.Length).AppendLine(");");
			source.AppendLine("\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t}");
			return;
		}

		source.AppendLine("\t\t\t\t\tif (value == null)");
		source.AppendLine("\t\t\t\t\t{");
		source.Append("\t\t\t\t\t\tScriptType.MessageArgumentCount(target, \"")
			.Append(Escape(group.Name)).AppendLine("\", 0, 1);");
		source.AppendLine("\t\t\t\t\t\treturn true;");
		source.AppendLine("\t\t\t\t\t}");

		if (first.Parameters[0].RefKind != RefKind.None)
		{
			source.Append("\t\t\t\t\tScriptType.MessageByRef(target, \"")
				.Append(Escape(group.Name)).AppendLine("\");");
			source.AppendLine("\t\t\t\t\treturn true;");
			source.AppendLine("\t\t\t\t}");
			return;
		}

		var argIndex = 0;
		var emittedPatterns = new HashSet<string>(StringComparer.Ordinal);
		var exhaustive = false;
		if (CanUseAccessor(first, compilation) && TryGetTypeCode(first.Parameters[0].Type.SpecialType, out var firstToCode))
		{
			foreach (var sourceType in NumericSpecialTypes)
			{
				if (!TryGetTypeCode(sourceType, out var fromCode) || fromCode == firstToCode)
				{
					continue;
				}

				if ((firstToCode == 9 && (fromCode == 13 || fromCode == 14))
					|| (firstToCode == 13 && (fromCode == 9 || fromCode == 14))
					|| (firstToCode == 14 && (fromCode == 9 || fromCode == 13)))
				{
					var keyword = KeywordFor(sourceType);
					if (keyword == null || !emittedPatterns.Add(keyword))
					{
						continue;
					}

					EmitNumericCall(source, "\t\t\t\t\t", first, sourceType, CachedTypeName(first.Parameters[0].Type, typeNames), accessors, iEnumerator, typeNames, argIndex++);
				}
			}
		}

		foreach (var candidate in group.Candidates)
		{
			if (!CanUseAccessor(candidate, compilation))
			{
				continue;
			}

			var parameter = candidate.Parameters[0].Type;
			var parameterType = CachedTypeName(parameter, typeNames);
			var parameterPatternType = PatternTypeName(parameter, typeNames);
			if (emittedPatterns.Add(parameterPatternType))
			{
				source.Append("\t\t\t\t\tif (value is ").Append(parameterPatternType).Append(" arg").Append(argIndex++).AppendLine(")");
				source.AppendLine("\t\t\t\t\t{");
				AppendCallStatement(source, "\t\t\t\t\t\t", candidate, accessors, "arg" + (argIndex - 1), true, iEnumerator, typeNames);
				source.AppendLine("\t\t\t\t\t\treturn true;");
				source.AppendLine("\t\t\t\t\t}");
				if (parameterPatternType == "object")
				{
					exhaustive = true;
					break;
				}
			}

			if (!TryGetTypeCode(parameter.SpecialType, out var toCode))
			{
				continue;
			}

			foreach (var sourceType in NumericSpecialTypes)
			{
				if (!TryGetTypeCode(sourceType, out var fromCode) || fromCode == toCode || !Widens(fromCode, toCode))
				{
					continue;
				}

				var keyword = KeywordFor(sourceType);
				if (keyword == null || !emittedPatterns.Add(keyword))
				{
					continue;
				}

				EmitNumericCall(source, "\t\t\t\t\t", candidate, sourceType, parameterType, accessors, iEnumerator, typeNames, argIndex++);
			}
		}

		if (!exhaustive)
		{
			foreach (var candidate in group.Candidates)
			{
				if (!CanUseAccessor(candidate, compilation))
				{
					continue;
				}

				var parameter = candidate.Parameters[0];
				if (!parameter.IsParams || parameter.Type is not IArrayTypeSymbol arrayType)
				{
					continue;
				}

				var elementType = arrayType.ElementType;
				var elementTypeName = CachedTypeName(elementType, typeNames);
				var elementPatternType = PatternTypeName(elementType, typeNames);
				var arrayTypeName = CachedTypeName(parameter.Type, typeNames);
				if (emittedPatterns.Add(elementPatternType))
				{
					source.Append("\t\t\t\t\tif (value is ").Append(elementPatternType).Append(" param").Append(argIndex++).AppendLine(")");
					source.AppendLine("\t\t\t\t\t{");
					AppendCallStatement(source, "\t\t\t\t\t\t", candidate, accessors, "new " + arrayTypeName + " { param" + (argIndex - 1) + " }", true, iEnumerator, typeNames);
					source.AppendLine("\t\t\t\t\t\treturn true;");
					source.AppendLine("\t\t\t\t\t}");
					if (elementPatternType == "object")
					{
						exhaustive = true;
						break;
					}
				}

				if (!TryGetTypeCode(elementType.SpecialType, out var toCode))
				{
					continue;
				}

				foreach (var sourceType in NumericSpecialTypes)
				{
					if (!TryGetTypeCode(sourceType, out var fromCode) || fromCode == toCode || !Widens(fromCode, toCode))
					{
						continue;
					}

					var keyword = KeywordFor(sourceType);
					if (keyword == null || !emittedPatterns.Add(keyword))
					{
						continue;
					}

					source.Append("\t\t\t\t\tif (value is ").Append(keyword).Append(" paramN").Append(argIndex++).AppendLine(")");
					source.AppendLine("\t\t\t\t\t{");
					var argument = "new " + arrayTypeName + " { (" + elementTypeName + ")paramN" + (argIndex - 1) + " }";
					AppendCallStatement(source, "\t\t\t\t\t\t", candidate, accessors, argument, true, iEnumerator, typeNames);
					source.AppendLine("\t\t\t\t\t\treturn true;");
					source.AppendLine("\t\t\t\t\t}");
				}
			}
		}

		if (!exhaustive)
		{
			source.Append("\t\t\t\t\tScriptType.MessageNotFound(target, \"")
				.Append(Escape(group.Name)).AppendLine("\");");
		}
		source.AppendLine("\t\t\t\t\treturn true;");
		source.AppendLine("\t\t\t\t}");
	}

	private static void EmitNumericCall(StringBuilder source, string indent, IMethodSymbol method, SpecialType sourceType, string targetType, Dictionary<IMethodSymbol, AccessorInfo> accessors, INamedTypeSymbol? iEnumerator, Dictionary<ITypeSymbol, string> typeNames, int index)
	{
		var keyword = KeywordFor(sourceType);
		source.Append(indent).Append("if (value is ").Append(keyword).Append(" n").Append(index).AppendLine(")");
		source.AppendLine(indent + "{");
		AppendCallStatement(source, indent + "\t", method, accessors, "((" + targetType + ")n" + index + ")", true, iEnumerator, typeNames);
		source.AppendLine(indent + "\treturn true;");
		source.AppendLine(indent + "}");
	}

	private static void AppendCallStatement(StringBuilder source, string indent, IMethodSymbol method, Dictionary<IMethodSymbol, AccessorInfo> accessors, string? argument, bool startCoroutine, INamedTypeSymbol? iEnumerator, Dictionary<ITypeSymbol, string> typeNames)
	{
		source.Append(indent).Append(CallExpression(method, accessors, argument, startCoroutine, iEnumerator, typeNames)).AppendLine(";");
	}

	private static string CallExpression(IMethodSymbol method, Dictionary<IMethodSymbol, AccessorInfo> accessors, string? argument, bool startCoroutine, INamedTypeSymbol? iEnumerator, Dictionary<ITypeSymbol, string> typeNames)
	{
		var accessor = accessors[method];
		var directArgument = argument;
		if (directArgument != null && method.Parameters.Length == 1)
		{
			directArgument = "((" + CachedTypeName(method.Parameters[0].Type, typeNames) + ")" + directArgument + ")";
		}

		var call = accessor.Direct
			? "((" + accessor.ClosedTargetType + ")target)." + EscapeIdentifier(method.Name)
				+ "(" + (directArgument ?? string.Empty) + ")"
			: AccessorName(accessor) + "(Unsafe.As<" + accessor.ClosedTargetType + ">(target)"
				+ (argument == null ? string.Empty : ", " + argument) + ")";
		if (startCoroutine && IsCoroutineReturn(method, iEnumerator))
		{
			return "target.StartCoroutine(" + call + ")";
		}

		return call;
	}

	private static string AccessorName(AccessorInfo accessor)
	{
		return accessor.Holder
			+ (accessor.TypeArguments.Length == 0 ? string.Empty : "<" + accessor.TypeArguments + ">")
			+ "." + accessor.Method;
	}
}
