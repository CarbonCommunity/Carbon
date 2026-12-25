using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	private sealed record SemanticSnapshot(
		GeneratorDriver Driver,
		Dictionary<string, string> Files,
		Diagnostic[] Diagnostics);

	private static SemanticSnapshot RunSemantic(GeneratorDriver? driver, Compilation compilation)
	{
		driver ??= CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver = ((CSharpGeneratorDriver)driver).RunGenerators((CSharpCompilation)compilation);
		var result = driver.GetRunResult().Results.Single();
		var files = result.GeneratedSources.ToDictionary(
			x => x.HintName,
			x => x.SourceText.ToString(),
			StringComparer.Ordinal);
		return new SemanticSnapshot(driver, files, result.Diagnostics.ToArray());
	}

	private static void AssertSemanticIncrementalMatchesFresh(
		SemanticSnapshot incremental,
		Compilation compilation)
	{
		var fresh = RunSemantic(null, compilation);
		Assert.Equal(fresh.Files.Keys.OrderBy(x => x, StringComparer.Ordinal), incremental.Files.Keys.OrderBy(x => x, StringComparer.Ordinal));
		foreach (var pair in fresh.Files)
		{
			Assert.Equal(pair.Value, incremental.Files[pair.Key]);
		}
		Assert.Equal(
			fresh.Diagnostics.Select(x => x.Id + ":" + x.GetMessage() + ":" + x.Location.GetLineSpan()),
			incremental.Diagnostics.Select(x => x.Id + ":" + x.GetMessage() + ":" + x.Location.GetLineSpan()));
	}

	[Fact]
	public void EditingBaseClassInAnotherFileRegeneratesDerivedTableOnly()
	{
		var basePath = "Base.cs";
		var derivedPath = "Derived.cs";
		var gammaPath = "Gamma.cs";
		var baseSource = """
			using Ferrite;
			namespace Tests
			{
				public class BaseComponent : MonoBehaviour
				{
					public void Awake() { }
				}
			}
			""";
		const string derivedSource = """
			using Ferrite;
			namespace Tests
			{
				public class DerivedComponent : BaseComponent
				{
					public void Update() { }
				}
			}
			""";
		const string gammaSource = """
			using Ferrite;
			namespace Tests
			{
				public class GammaComponent : MonoBehaviour
				{
					public void LateUpdate() { }
				}
			}
			""";

		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var baseTree = CSharpSyntaxTree.ParseText(baseSource, parseOptions, basePath);
		var derivedTree = CSharpSyntaxTree.ParseText(derivedSource, parseOptions, derivedPath);
		var gammaTree = CSharpSyntaxTree.ParseText(gammaSource, parseOptions, gammaPath);
		var compilation = CSharpCompilation.Create(
			"SemanticBase_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, baseTree, derivedTree, gammaTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		Assert.Empty(compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error));

		var first = RunSemantic(null, compilation);
		var derivedHint = first.Files.Keys.Single(x => x.Contains("DerivedComponent", StringComparison.Ordinal));
		var baseHint = first.Files.Keys.Single(x => x.Contains("BaseComponent", StringComparison.Ordinal));
		var gammaHint = first.Files.Keys.Single(x => x.Contains("GammaComponent", StringComparison.Ordinal));
		var providerHint = "FerriteLifecycleTables.g.cs";

		var changedBase = baseSource.Replace("public void Awake() { }", "public void Awake() { }\n\t\t\t\t\tpublic void OnEnable() { }");
		var changedCompilation = compilation.ReplaceSyntaxTree(baseTree, CSharpSyntaxTree.ParseText(changedBase, parseOptions, basePath));
		var second = RunSemantic(first.Driver, changedCompilation);

		AssertSemanticIncrementalMatchesFresh(second, changedCompilation);
		Assert.NotEqual(first.Files[baseHint], second.Files[baseHint]);
		Assert.NotEqual(first.Files[derivedHint], second.Files[derivedHint]);
		Assert.Contains("OnEnable", second.Files[derivedHint]);
		Assert.Equal(first.Files[gammaHint], second.Files[gammaHint]);
		Assert.Equal(first.Files[providerHint], second.Files[providerHint]);
	}

	[Fact]
	public void AddingPartialPartInvalidatesAffectedTable()
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var partTree = CSharpSyntaxTree.ParseText("""
			using Ferrite;
			namespace Tests
			{
				public partial class PartialComponent : MonoBehaviour
				{
					public void Awake() { }
				}
			}
			""", parseOptions, "Partial.Part1.cs");
		var otherTree = CSharpSyntaxTree.ParseText("""
			using Ferrite;
			namespace Tests
			{
				public class OtherComponent : MonoBehaviour
				{
					public void Awake() { }
				}
			}
			""", parseOptions, "Other.cs");
		var compilation = CSharpCompilation.Create(
			"SemanticPartial_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, partTree, otherTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));

		var first = RunSemantic(null, compilation);
		var partialHint = first.Files.Keys.Single(x => x.Contains("PartialComponent", StringComparison.Ordinal));
		var otherHint = first.Files.Keys.Single(x => x.Contains("OtherComponent", StringComparison.Ordinal));
		var providerHint = "FerriteLifecycleTables.g.cs";

		var newPartTree = CSharpSyntaxTree.ParseText("""
			namespace Tests
			{
				public partial class PartialComponent
				{
					public void Update() { }
				}
			}
			""", parseOptions, "Partial.Part2.cs");
		var changedCompilation = compilation.AddSyntaxTrees(newPartTree);
		var second = RunSemantic(first.Driver, changedCompilation);

		AssertSemanticIncrementalMatchesFresh(second, changedCompilation);
		Assert.Contains("Update", second.Files[partialHint]);
		Assert.NotEqual(first.Files[partialHint], second.Files[partialHint]);
		Assert.Equal(first.Files[otherHint], second.Files[otherHint]);
		Assert.Equal(first.Files[providerHint], second.Files[providerHint]);
	}

	[Fact]
	public void AddingAttributesInvalidatesAffectedTableButNotProvider()
	{
		var source = """
			using Ferrite;
			namespace Tests
			{
				public class AttributedComponent : MonoBehaviour
				{
					public void Awake() { }
				}
			}
			""";
		var path = "Attributed.cs";
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path);
		var compilation = CSharpCompilation.Create(
			"SemanticAttributes_" + Guid.NewGuid().ToString("N"),
			new[] { CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs"), tree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));

		var first = RunSemantic(null, compilation);
		var hint = first.Files.Keys.Single(x => x.Contains("AttributedComponent", StringComparison.Ordinal));
		var providerHint = "FerriteLifecycleTables.g.cs";

		var changedSource = source.Replace(
			"public class AttributedComponent",
			"[DefaultExecutionOrder(25)]\n\t\t\t[DisallowMultipleComponent]\n\t\t\tpublic class AttributedComponent");
		var changedCompilation = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(changedSource, parseOptions, path));
		var second = RunSemantic(first.Driver, changedCompilation);

		AssertSemanticIncrementalMatchesFresh(second, changedCompilation);
		Assert.NotEqual(first.Files[hint], second.Files[hint]);
		Assert.Contains(", 25, null)", second.Files[hint]);
		Assert.Contains("DisallowMultiple => true", second.Files[hint]);
		Assert.Equal(first.Files[providerHint], second.Files[providerHint]);
	}

	[Fact]
	public void ChangingAccessibilityAcrossDependencyChangesSkipDecision()
	{
		var pluginName = "SemanticPlugin_" + Guid.NewGuid().ToString("N");
		var externalName = "ExternalLifecycle_" + Guid.NewGuid().ToString("N");
		var externalWithIvt = CompileReference($$"""
			using System.Runtime.CompilerServices;
			using Ferrite;

			[assembly: InternalsVisibleTo("{{pluginName}}")]

			namespace External
			{
				internal class Hidden { }

				public class ExternalBase : MonoBehaviour
				{
					internal void Take(Hidden value) { }
				}
			}
			""", externalName);
		var externalWithoutIvt = CompileReference("""
			using Ferrite;

			namespace External
			{
				internal class Hidden { }

				public class ExternalBase : MonoBehaviour
				{
					internal void Take(Hidden value) { }
				}
			}
			""", externalName);
		const string pluginSource = """
			using External;
			namespace Tests
			{
				public class Dependent : ExternalBase { }
			}
			""";
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var pluginTree = CSharpSyntaxTree.ParseText(pluginSource, parseOptions, "Dependent.cs");
		var compilation = CSharpCompilation.Create(
			pluginName,
			new[] { pluginTree },
			References.Append(externalWithIvt),
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		Assert.Empty(compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error));

		var first = RunSemantic(null, compilation);
		var hint = first.Files.Keys.Single(x => x.Contains("Dependent", StringComparison.Ordinal));
		Assert.DoesNotContain(first.Diagnostics, x => x.Id == "FER3002");

		var changedCompilation = compilation.RemoveAllReferences().AddReferences(References.Append(externalWithoutIvt));
		var second = RunSemantic(first.Driver, changedCompilation);

		AssertSemanticIncrementalMatchesFresh(second, changedCompilation);
		Assert.DoesNotContain(hint, second.Files.Keys);
		Assert.Contains(second.Diagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("Tests.Dependent", StringComparison.Ordinal));
	}

	[Fact]
	public void ChangingReferencedAssemblyMembersInvalidatesDependentTable()
	{
		var externalName = "ExternalChanged_" + Guid.NewGuid().ToString("N");
		var externalV1 = CompileReference("""
			using Ferrite;
			namespace External
			{
				public class Base : MonoBehaviour
				{
					public void Awake() { }
				}
			}
			""", externalName);
		var externalV2 = CompileReference("""
			using Ferrite;
			namespace External
			{
				public class Base : MonoBehaviour
				{
					public void Awake() { }
					public void OnEnable() { }
				}
			}
			""", externalName);
		const string pluginSource = """
			using External;
			namespace Tests
			{
				public class Derived : Base { public void Update() { } }
			}
			""";
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var pluginTree = CSharpSyntaxTree.ParseText(pluginSource, parseOptions, "Derived.cs");
		var compilation = CSharpCompilation.Create(
			"SemanticReference_" + Guid.NewGuid().ToString("N"),
			new[] { pluginTree },
			References.Append(externalV1),
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		Assert.Empty(compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error));

		var first = RunSemantic(null, compilation);
		var hint = first.Files.Keys.Single(x => x.Contains("Derived", StringComparison.Ordinal));
		Assert.DoesNotContain("OnEnable", first.Files[hint]);

		var changedCompilation = compilation.RemoveAllReferences().AddReferences(References.Append(externalV2));
		var second = RunSemantic(first.Driver, changedCompilation);

		AssertSemanticIncrementalMatchesFresh(second, changedCompilation);
		Assert.NotEqual(first.Files[hint], second.Files[hint]);
		Assert.Contains("OnEnable", second.Files[hint]);
	}

	[Fact]
	public void SequenceOfUnrelatedAndSemanticEditsMatchesFreshEveryTime()
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var baseSource = """
			using Ferrite;
			namespace Tests { public class Base : MonoBehaviour { public void Awake() { } } }
			""";
		var baseTree = CSharpSyntaxTree.ParseText(baseSource, parseOptions, "Base.cs");
		var derivedSource = """
			using Ferrite;
			namespace Tests { public partial class Derived : Base { public void Update() { } } }
			""";
		var derivedTree = CSharpSyntaxTree.ParseText(derivedSource, parseOptions, "Derived.cs");
		var otherSource = """
			using Ferrite;
			namespace Tests { public class Other : MonoBehaviour { public void Start() { } } }
			""";
		var otherTree = CSharpSyntaxTree.ParseText(otherSource, parseOptions, "Other.cs");
		var compilation = CSharpCompilation.Create(
			"SemanticSequence_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, baseTree, derivedTree, otherTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		var snapshot = RunSemantic(null, compilation);
		var derivedHint = snapshot.Files.Keys.Single(x => x.Contains("Derived", StringComparison.Ordinal));
		var otherHint = snapshot.Files.Keys.Single(x => x.Contains("Other", StringComparison.Ordinal));
		const string providerHint = "FerriteLifecycleTables.g.cs";

		// Unrelated body and formatting edits must not change any generated file.
		var formattedDerivedSource = derivedSource
			.Replace("public partial class Derived : Base { public void Update() { } }", "public partial class Derived : Base\n\t{\n\t\tpublic void Update() { /* body */ }\n\t}");
		Assert.NotEqual(derivedSource, formattedDerivedSource);
		var formattedDerivedTree = CSharpSyntaxTree.ParseText(formattedDerivedSource, parseOptions, "Derived.cs");
		compilation = compilation.ReplaceSyntaxTree(derivedTree, formattedDerivedTree);
		var afterFormatting = RunSemantic(snapshot.Driver, compilation);
		AssertSemanticIncrementalMatchesFresh(afterFormatting, compilation);
		Assert.Equal(snapshot.Files.Keys.OrderBy(x => x, StringComparer.Ordinal), afterFormatting.Files.Keys.OrderBy(x => x, StringComparer.Ordinal));
		foreach (var pair in snapshot.Files)
		{
			Assert.Equal(pair.Value, afterFormatting.Files[pair.Key]);
		}
		snapshot = afterFormatting;

		// A new partial part is a semantic change.
		var newPart = CSharpSyntaxTree.ParseText("""
			namespace Tests { public partial class Derived { public void OnEnable() { } } }
			""", parseOptions, "Derived.Part2.cs");
		compilation = compilation.AddSyntaxTrees(newPart);
		var afterPartial = RunSemantic(snapshot.Driver, compilation);
		AssertSemanticIncrementalMatchesFresh(afterPartial, compilation);
		Assert.Contains("OnEnable", afterPartial.Files[derivedHint]);
		Assert.Equal(snapshot.Files[otherHint], afterPartial.Files[otherHint]);
		Assert.Equal(snapshot.Files[providerHint], afterPartial.Files[providerHint]);
		snapshot = afterPartial;

		// Changing the base class in another file affects Derived.
		var changedBaseSource = baseSource.Replace("public void Awake() { }", "public void Awake() { } public void OnDestroy() { }");
		var changedBaseTree = CSharpSyntaxTree.ParseText(changedBaseSource, parseOptions, "Base.cs");
		compilation = compilation.ReplaceSyntaxTree(baseTree, changedBaseTree);
		var afterBase = RunSemantic(snapshot.Driver, compilation);
		AssertSemanticIncrementalMatchesFresh(afterBase, compilation);
		Assert.Contains("OnDestroy", afterBase.Files[derivedHint]);
		Assert.Equal(snapshot.Files[otherHint], afterBase.Files[otherHint]);
		Assert.Equal(snapshot.Files[providerHint], afterBase.Files[providerHint]);
	}
}
