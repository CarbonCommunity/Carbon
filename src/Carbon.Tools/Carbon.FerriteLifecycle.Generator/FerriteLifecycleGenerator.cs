#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
		var tables = context.SyntaxProvider
			.CreateSyntaxProvider(
				static (node, _) => node is TypeDeclarationSyntax declaration
					&& (declaration.BaseList?.Types.Count > 0 || declaration.Modifiers.Any(SyntaxKind.PartialKeyword)),
				static (syntaxContext, cancellationToken) => TryCreateTable(syntaxContext, cancellationToken))
			.Where(static model => model is not null)
			.Select(static (model, _) => model!)
			.WithTrackingName("LifecycleTables");

		context.RegisterSourceOutput(tables, static (production, model) => EmitTable(production, model));

		var registrations = tables
			.Where(static model => model.Source is not null)
			.Select(static (model, _) => new TableRegistration(model.TypeName, model.ClassName))
			.WithTrackingName("LifecycleRegistrations");

		context.RegisterSourceOutput(registrations.Collect(), static (production, items) => EmitProvider(production, items));
	}

	private static TableModel? TryCreateTable(GeneratorSyntaxContext context, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var node = (TypeDeclarationSyntax)context.Node;
		if (context.SemanticModel.GetDeclaredSymbol(node, cancellationToken) is not INamedTypeSymbol type)
		{
			return null;
		}

		var primaryDeclaration = type.DeclaringSyntaxReferences
			.Select(reference => reference.GetSyntax(cancellationToken))
			.OfType<TypeDeclarationSyntax>()
			.FirstOrDefault(declaration => declaration.BaseList?.Types.Count > 0);
		if (primaryDeclaration == null
			|| primaryDeclaration.SyntaxTree != node.SyntaxTree
			|| primaryDeclaration.Span != node.Span)
		{
			return null;
		}

		var compilation = context.SemanticModel.Compilation;
		var monoBehaviour = compilation.GetTypeByMetadataName("Ferrite.MonoBehaviour");
		if (monoBehaviour == null || !DerivesFrom(type, monoBehaviour))
		{
			return null;
		}

		var providerBase = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptTableProvider");
		var scriptType = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptType");
		var scriptMessage = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptMessage");
		var scriptMessages = compilation.GetTypeByMetadataName("Ferrite.Lifecycle.ScriptMessages");
		var iEnumerator = compilation.GetTypeByMetadataName("System.Collections.IEnumerator");
		var defaultExecutionOrder = compilation.GetTypeByMetadataName("Ferrite.DefaultExecutionOrder");
		var disallowMultiple = compilation.GetTypeByMetadataName("Ferrite.DisallowMultipleComponent");
		var requireComponent = compilation.GetTypeByMetadataName("Ferrite.RequireComponent");
		if (providerBase == null || scriptType == null || scriptMessage == null || scriptMessages == null)
		{
			return null;
		}

		var typeName = type.ToDisplayString(FullyQualified);
		TableModel Skip(string reason)
		{
			return TableModel.Skip(typeName, CreateSkip(type, reason), CreateHotLifecycleFallback(type, reason, monoBehaviour));
		}

		try
		{
			if (type.TypeKind != TypeKind.Class
				|| type.IsStatic
				|| type.IsImplicitlyDeclared
				|| (type.Name.Length > 0 && type.Name[0] == '<'))
			{
				return null;
			}

			if (HasAnyTypeParameters(type))
			{
				return Skip("open generic MonoBehaviour types cannot be emitted because generated code cannot name their type parameters");
			}

			if (IsFileLocal(type))
			{
				return Skip("file-local types are not accessible to generated code; remove the 'file' modifier or keep reflection fallback");
			}

			if (IsObsoleteError(type))
			{
				return Skip("the type or a containing type is marked obsolete as error or has a custom ObsoleteAttribute.DiagnosticId; generated code cannot reference it safely");
			}

			if (IsExperimental(type))
			{
				return Skip("the type or a containing type is marked experimental; generated code cannot reference it safely");
			}

			if (!IsAccessible(type, compilation))
			{
				var typeIssue = DescribeInaccessibleType(type, compilation);
				return Skip("the type is not accessible to generated code: " + (typeIssue ?? typeName));
			}

			var methodTargets = new Dictionary<IMethodSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
			var levels = CollectLevels(type, monoBehaviour, methodTargets, compilation, out var levelsFailure);
			if (levels == null)
			{
				return Skip(levelsFailure ?? "a base type is not accessible to generated code");
			}

			var dispatchFailure = FindUnsupportedDispatchSignature(levels, compilation);
			if (dispatchFailure != null)
			{
				return Skip(dispatchFailure);
			}

			var requiredComponents = GetRequiredComponents(type, requireComponent);
			foreach (var requiredComponent in requiredComponents)
			{
				var requiredIssue = DescribeInaccessibleType(requiredComponent, compilation);
				if (requiredIssue != null)
				{
					return Skip("RequireComponent references " + requiredIssue);
				}
			}

			var className = SafeName(typeName);
			var typeSource = new StringBuilder(1024);
			EmitType(typeSource, type, className, iEnumerator, defaultExecutionOrder, disallowMultiple, compilation, levels, methodTargets, requiredComponents);
			return TableModel.Success(typeName, className, BuildTableSource(typeSource.ToString()));
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return TableModel.Failure(typeName, CreateFailure(type, ex));
		}
	}
}
