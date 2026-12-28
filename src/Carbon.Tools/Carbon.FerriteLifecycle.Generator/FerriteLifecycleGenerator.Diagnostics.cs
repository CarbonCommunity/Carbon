#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Carbon.FerriteLifecycle;

public sealed partial class FerriteLifecycleGenerator
{
	private static readonly DiagnosticDescriptor GenerationFailed = new(
		id: "FER3001",
		title: "Ferrite lifecycle table generation failed",
		messageFormat: "Failed to generate Ferrite lifecycle table for '{0}': {1}. Reflection fallback will be used.",
		category: "Ferrite.Lifecycle",
		defaultSeverity: DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor TableSkipped = new(
		id: "FER3002",
		title: "Ferrite lifecycle table skipped",
		messageFormat: "Skipped Ferrite lifecycle table for '{0}': {1}. Reflection fallback will be used.",
		category: "Ferrite.Lifecycle",
		defaultSeverity: DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor HotLifecycleFallback = new(
		id: "FER3003",
		title: "Ferrite lifecycle fallback covers hot callbacks",
		messageFormat: "Skipped Ferrite lifecycle table for '{0}': {1}. Reflection fallback will handle hot lifecycle callbacks: {2}.",
		category: "Ferrite.Lifecycle",
		defaultSeverity: DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private static readonly HashSet<string> HotLifecycleNames = new(StringComparer.Ordinal)
	{
		"FixedUpdate",
		"Update",
		"LateUpdate"
	};

	private static Diagnostic CreateSkip(INamedTypeSymbol type, string reason)
	{
		return Diagnostic.Create(TableSkipped, LocationOf(type), type.ToDisplayString(), reason);
	}

	private static Diagnostic? CreateHotLifecycleFallback(INamedTypeSymbol type, string reason, INamedTypeSymbol? monoBehaviour)
	{
		var hotCallbacks = FindHotLifecycleCallbacks(type, monoBehaviour);
		if (hotCallbacks.Count == 0)
		{
			return null;
		}

		return Diagnostic.Create(
			HotLifecycleFallback,
			LocationOf(type),
			type.ToDisplayString(),
			reason,
			string.Join(", ", hotCallbacks));
	}

	private static List<string> FindHotLifecycleCallbacks(INamedTypeSymbol type, INamedTypeSymbol? monoBehaviour)
	{
		var callbacks = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		for (var current = type; current != null; current = current.BaseType)
		{
			if (monoBehaviour != null && SymbolEqualityComparer.Default.Equals(current, monoBehaviour))
			{
				break;
			}

			foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
			{
				if (method.MethodKind != MethodKind.Ordinary
					|| method.IsStatic
					|| method.IsGenericMethod
					|| method.Parameters.Length != 0
					|| !HotLifecycleNames.Contains(method.Name)
					|| !seen.Add(method.Name))
				{
					continue;
				}

				if (method.ReturnsVoid)
				{
					callbacks.Add(method.Name);
				}
			}
		}

		callbacks.Sort(StringComparer.Ordinal);
		return callbacks;
	}

	private static Diagnostic CreateFailure(INamedTypeSymbol type, Exception exception)
	{
		return Diagnostic.Create(
			GenerationFailed,
			LocationOf(type),
			type.ToDisplayString(),
			exception.GetType().Name + ": " + exception.Message);
	}

	private static Location LocationOf(INamedTypeSymbol type)
	{
		return type.Locations.FirstOrDefault() ?? Location.None;
	}
}
