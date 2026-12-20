#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Carbon.FerriteLifecycle;

[Generator(LanguageNames.CSharp)]
public sealed partial class FerriteLifecycleGenerator : IIncrementalGenerator
{
	private const string ProviderName = "ScriptTables";
	private const string ProviderNamespace = "Ferrite.Generated.Lifecycle";
	private const string SourceFileName = "FerriteLifecycleTables.g.cs";
	private const string GeneratorName = "Carbon.FerriteLifecycle.Generator";
	private const string GeneratorVersion = "1.1.0";

	private static readonly SymbolDisplayFormat FullyQualified = SymbolDisplayFormat.FullyQualifiedFormat;

	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		context.RegisterSourceOutput(context.CompilationProvider, static (production, compilation) => Execute(compilation, production));
	}

	private static void Execute(Compilation compilation, SourceProductionContext context)
	{
		var monoBehaviour = compilation.GetTypeByMetadataName("Ferrite.MonoBehaviour");
		var providerBase = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptTableProvider");
		var scriptType = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptType");
		var scriptMessage = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptMessage");
		var scriptMessages = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptMessages");
		var iEnumerator = compilation.GetTypeByMetadataName("System.Collections.IEnumerator");
		var defaultExecutionOrder = compilation.GetTypeByMetadataName("Ferrite.DefaultExecutionOrder");
		var disallowMultiple = compilation.GetTypeByMetadataName("Ferrite.DisallowMultipleComponent");
		var requireComponent = compilation.GetTypeByMetadataName("Ferrite.RequireComponent");

		if (monoBehaviour == null || providerBase == null || scriptType == null || scriptMessage == null || scriptMessages == null)
		{
			return;
		}

		context.CancellationToken.ThrowIfCancellationRequested();

		var all = new List<INamedTypeSymbol>();
		CollectTypes(compilation.Assembly.GlobalNamespace, all);
		all.Sort((left, right) => string.CompareOrdinal(left.ToDisplayString(FullyQualified), right.ToDisplayString(FullyQualified)));

		var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
		var usedNames = new HashSet<string>(StringComparer.Ordinal);
		var emitted = new List<(INamedTypeSymbol Type, string Name, string Source)>();
		foreach (var type in all)
		{
			context.CancellationToken.ThrowIfCancellationRequested();

			if (type.TypeKind != TypeKind.Class
			    || type.IsStatic
			    || type.IsImplicitlyDeclared
			    || (type.Name.Length > 0 && type.Name[0] == '<'))
			{
				continue;
			}

			try
			{
				if (!DerivesFrom(type, monoBehaviour))
				{
					continue;
				}

				if (type.IsGenericType || GetAllTypeParameters(type).Count > 0)
				{
					ReportSkip(context, type, "generic MonoBehaviour types cannot be emitted");
					continue;
				}

				if (IsFileLocal(type))
				{
					ReportSkip(context, type, "file-local types are not accessible to generated code");
					continue;
				}

				if (IsObsoleteError(type))
				{
					ReportSkip(context, type, "the type is marked obsolete as error");
					continue;
				}

				if (!IsAccessible(type, compilation))
				{
					ReportSkip(context, type, "the type is not accessible to generated code");
					continue;
				}

				if (HasUnsupportedDispatchSignatures(type, monoBehaviour, compilation))
				{
					ReportSkip(context, type, "a dispatch signature cannot be emitted safely");
					continue;
				}

				if (HasUnsupportedRequiredComponents(type, requireComponent, compilation))
				{
					ReportSkip(context, type, "RequireComponent references an inaccessible type");
					continue;
				}

				if (!seen.Add(type))
				{
					continue;
				}

				var name = SafeName(type, usedNames);
				var typeSource = new StringBuilder();
				EmitType(typeSource, type, name, monoBehaviour, iEnumerator, defaultExecutionOrder, disallowMultiple, requireComponent, compilation);
				emitted.Add((type, name, typeSource.ToString()));
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex)
			{
				ReportFailure(context, type, ex);
			}
		}

		EmitSource(context, emitted);
	}
}
