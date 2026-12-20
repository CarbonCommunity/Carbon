#nullable enable

using System;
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

	private static void ReportSkip(SourceProductionContext context, INamedTypeSymbol type, string reason)
	{
		context.ReportDiagnostic(Diagnostic.Create(TableSkipped, LocationOf(type), type.ToDisplayString(), reason));
	}

	private static void ReportFailure(SourceProductionContext context, INamedTypeSymbol type, Exception exception)
	{
		context.ReportDiagnostic(Diagnostic.Create(
			GenerationFailed,
			LocationOf(type),
			type.ToDisplayString(),
			exception.GetType().Name + ": " + exception.Message));
	}

	private static Location LocationOf(INamedTypeSymbol type)
	{
		return type.Locations.FirstOrDefault() ?? Location.None;
	}
}
