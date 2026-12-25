using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	[Fact]
	public void GeneratedTablesUseOneFilePerType()
	{
		var source = """
			using Ferrite;

			namespace Tests
			{
				public class Alpha : MonoBehaviour { public void Update() { } }
				public class Beta : MonoBehaviour { public void Awake() { } }
				public class Gamma : MonoBehaviour { public void Start() { } }
			}
			""";

		var (generated, _, _) = Build(source);

		Assert.Equal(4, generated.GeneratedFiles.Length);
		Assert.Contains(generated.GeneratedFiles, x => x.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal));
		Assert.Contains(generated.GeneratedFiles, x => x.Contains("S_global_c_cTests_dAlpha", StringComparison.Ordinal));
		Assert.Contains(generated.GeneratedFiles, x => x.Contains("S_global_c_cTests_dBeta", StringComparison.Ordinal));
		Assert.Contains(generated.GeneratedFiles, x => x.Contains("S_global_c_cTests_dGamma", StringComparison.Ordinal));
		Assert.Equal(generated.GeneratedFiles.Length, generated.GeneratedFiles.Distinct(StringComparer.Ordinal).Count());
	}

	[Fact]
	public void SimilarTypeNamesDoNotCollideInGeneratedFiles()
	{
		var source = """
			using Ferrite;

			namespace Tests
			{
				public class A_B : MonoBehaviour { public void Update() { } }
				public class A
				{
					public class B : MonoBehaviour { public void Update() { } }
				}
			}
			""";

		var (generated, generatedSource, _) = Build(source);

		Assert.Equal(3, generated.GeneratedFiles.Length);
		Assert.Equal(generated.GeneratedFiles.Length, generated.GeneratedFiles.Distinct(StringComparer.Ordinal).Count());
		Assert.Contains("global::Tests.A_B", generatedSource);
		Assert.Contains("global::Tests.A.B", generatedSource);
		Assert.NotNull(generated.Table("Tests.A_B"));
		Assert.NotNull(generated.Table("Tests.A+B"));
	}

	[Fact]
	public void ChangingOneTypeOnlyRegeneratesThatTypeFile()
	{
		const string alphaSource = """
			using Ferrite;

			namespace Tests
			{
				public class Alpha : MonoBehaviour { public void Update() { } }
			}
			""";
		const string betaSource = """
			using Ferrite;

			namespace Tests
			{
				public class Beta : MonoBehaviour { public void Awake() { } }
			}
			""";
		const string changedBetaSource = """
			using Ferrite;

			namespace Tests
			{
				public class Beta : MonoBehaviour
				{
					public void Awake() { }
					public void OnEnable() { }
				}
			}
			""";

		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var alphaTree = CSharpSyntaxTree.ParseText(alphaSource, parseOptions, "Alpha.cs");
		var betaTree = CSharpSyntaxTree.ParseText(betaSource, parseOptions, "Beta.cs");
		var compilation = CSharpCompilation.Create(
			"Incremental_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, alphaTree, betaTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable));

		GeneratorDriver driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver = driver.RunGenerators(compilation);
		var first = GeneratedSources(driver);

		var alphaHint = first.Keys.Single(x => x.Contains("S_global_c_cTests_dAlpha", StringComparison.Ordinal));
		var betaHint = first.Keys.Single(x => x.Contains("S_global_c_cTests_dBeta", StringComparison.Ordinal));
		Assert.Contains("FerriteLifecycleTables.g.cs", first.Keys);

		var changedBetaTree = CSharpSyntaxTree.ParseText(changedBetaSource, parseOptions, "Beta.cs");
		var updatedCompilation = compilation.ReplaceSyntaxTree(betaTree, changedBetaTree);
		driver = driver.RunGenerators(updatedCompilation);
		var second = GeneratedSources(driver);

		Assert.Equal(first[alphaHint], second[alphaHint]);
		Assert.NotEqual(first[betaHint], second[betaHint]);
		Assert.Equal(first["FerriteLifecycleTables.g.cs"], second["FerriteLifecycleTables.g.cs"]);
		Assert.Equal(second.Keys.OrderBy(x => x, StringComparer.Ordinal), first.Keys.OrderBy(x => x, StringComparer.Ordinal));
	}

	[Fact]
	public void UnrelatedEditKeepsGeneratedFilesStable()
	{
		const string alphaSource = """
			using Ferrite;

			namespace Tests
			{
				public class Alpha : MonoBehaviour { public void Update() { } }
			}
			""";
		const string betaSource = """
			using Ferrite;

			namespace Tests
			{
				public class Beta : MonoBehaviour { public void Awake() { } }
			}
			""";

		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var alphaTree = CSharpSyntaxTree.ParseText(alphaSource, parseOptions, "Alpha.cs");
		var betaTree = CSharpSyntaxTree.ParseText(betaSource, parseOptions, "Beta.cs");
		var compilation = CSharpCompilation.Create(
			"Stable_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, alphaTree, betaTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable));

		GeneratorDriver driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver = driver.RunGenerators(compilation);
		var first = GeneratedSources(driver);

		var changedAlphaTree = CSharpSyntaxTree.ParseText(alphaSource + "\n// unrelated comment\n", parseOptions, "Alpha.cs");
		driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(alphaTree, changedAlphaTree));
		var second = GeneratedSources(driver);

		Assert.Equal(first.Keys.OrderBy(x => x, StringComparer.Ordinal), second.Keys.OrderBy(x => x, StringComparer.Ordinal));
		foreach (var pair in first)
		{
			Assert.Equal(pair.Value, second[pair.Key]);
		}
	}

	[Fact]
	public void UnrelatedEditUsesIncrementalCaches()
	{
		const string source = """
			using Ferrite;

			namespace Tests
			{
				public class Alpha : MonoBehaviour { public void Update() { } }
				public class Beta : MonoBehaviour { public void Awake() { } }
			}
			""";

		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var sourceTree = CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs");
		var compilation = CSharpCompilation.Create(
			"Cache_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, sourceTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable));

		GeneratorDriver driver = CreateTrackingDriver(parseOptions);
		driver = driver.RunGenerators(compilation);
		var first = TrackedOutputs(driver);
		Assert.NotEmpty(first);
		Assert.Contains(first, x => x.Reason == "New");

		var changedTree = CSharpSyntaxTree.ParseText(source + "\n// unrelated comment\n", parseOptions, "Test.cs");
		driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(sourceTree, changedTree));
		var second = TrackedOutputs(driver);

		Assert.NotEmpty(second);
		Assert.Contains(second, x => x.Reason == "Cached" || x.Reason == "Unchanged");
		Assert.DoesNotContain(second, x => x.Reason == "Modified" || x.Reason == "New");
	}

	[Fact]
	public void InternalNestedComponentWithPrivateLifecycleIsGenerated()
	{
		var source = """
			using Ferrite;

			namespace Tests
			{
				internal class Plugin
				{
					internal class Component : MonoBehaviour
					{
						private void OnDestroy() { }
						public void Update() { }
					}
				}
			}
			""";

		var (generated, _, _) = Build(source);

		Assert.NotNull(generated.Table("Tests.Plugin+Component"));
		Assert.DoesNotContain(generated.GeneratorDiagnostics, x => x.Id == "FER3002");
	}

	[Fact]
	public void KnownFallbackPatternsAreClassifiedAsWarnings()
	{
		var source = """
			using System.Collections;
			using Ferrite;

			namespace Tests
			{
				internal class Plugin
				{
					private class HiddenComponent : MonoBehaviour
					{
						public void Update() { }
					}

					internal class PayloadComponentLike : MonoBehaviour
					{
						private class PayloadItem { }
						private IEnumerator Download(PayloadItem item) { yield break; }
						private void OnDestroy() { }
					}

					internal class VisibleComponent : MonoBehaviour
					{
						public void Update() { }
					}
				}
			}
			""";

		var (generated, _, _) = Build(source);

		Assert.NotNull(generated.Table("Tests.Plugin+VisibleComponent"));
		Assert.Null(generated.Table("Tests.Plugin+HiddenComponent"));
		Assert.Null(generated.Table("Tests.Plugin+PayloadComponentLike"));
		var hiddenDiagnostic = Assert.Single(generated.GeneratorDiagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("HiddenComponent", StringComparison.Ordinal));
		Assert.Equal(DiagnosticSeverity.Warning, hiddenDiagnostic.Severity);
		Assert.Contains("private nested type in 'Tests.Plugin'", hiddenDiagnostic.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("make it public or internal", hiddenDiagnostic.GetMessage(), StringComparison.Ordinal);

		var signatureDiagnostic = Assert.Single(generated.GeneratorDiagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("PayloadComponentLike", StringComparison.Ordinal));
		Assert.Equal(DiagnosticSeverity.Warning, signatureDiagnostic.Severity);
		Assert.Contains("dispatch signature", signatureDiagnostic.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("Download", signatureDiagnostic.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("parameter 'item'", signatureDiagnostic.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("PayloadItem", signatureDiagnostic.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("private nested type in 'Tests.Plugin.PayloadComponentLike'", signatureDiagnostic.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("make it public or internal", signatureDiagnostic.GetMessage(), StringComparison.Ordinal);
		Assert.DoesNotContain(generated.GeneratorDiagnostics, x => x.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void FiveHundredTypesStayWithinGenerationBudget()
	{
		var source = new StringBuilder();
		source.AppendLine("using Ferrite;");
		source.AppendLine("namespace Tests");
		source.AppendLine("{");
		for (var i = 0; i < 500; i++)
		{
			source.Append("\tpublic class BenchType").Append(i).AppendLine(" : MonoBehaviour { public void Update() { } }");
		}
		source.AppendLine("}");

		var stopwatch = Stopwatch.StartNew();
		var (generated, generatedSource, _) = Build(source.ToString());
		stopwatch.Stop();

		Assert.Equal(501, generated.GeneratedFiles.Length);
		Assert.Equal(generated.GeneratedFiles.Length, generated.GeneratedFiles.Distinct(StringComparer.Ordinal).Count());
		Assert.True(generatedSource.Length < 3_000_000, $"Generated source is too large: {generatedSource.Length} characters.");
		Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Generation took {stopwatch.Elapsed.TotalSeconds:F2}s.");
	}

	private static Dictionary<string, string> GeneratedSources(GeneratorDriver driver)
	{
		var result = driver.GetRunResult().Results.Single();
		return result.GeneratedSources.ToDictionary(
			x => x.HintName,
			x => x.SourceText.ToString(),
			StringComparer.Ordinal);
	}

	private static CSharpGeneratorDriver CreateTrackingDriver(CSharpParseOptions parseOptions)
	{
		return CSharpGeneratorDriver.Create(
			new ISourceGenerator[] { new FerriteLifecycleGenerator().AsSourceGenerator() },
			null,
			parseOptions,
			null,
			new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
	}

	private static List<TrackedOutput> TrackedOutputs(GeneratorDriver driver)
	{
		var result = driver.GetRunResult().Results.Single();
		var outputs = new List<TrackedOutput>();
		foreach (var pair in result.TrackedSteps)
		{
			foreach (var step in pair.Value)
			{
				var stepType = step.GetType();
				var stepName = stepType.GetProperty("Name")?.GetValue(step)?.ToString() ?? string.Empty;
				if (stepType.GetProperty("Outputs")?.GetValue(step) is not System.Collections.IEnumerable stepOutputs)
				{
					continue;
				}

				foreach (var output in stepOutputs)
				{
					var outputType = output!.GetType();
					var reason = outputType.GetField("Item2")?.GetValue(output)?.ToString()
						?? outputType.GetProperty("Reason")?.GetValue(output)?.ToString()
						?? string.Empty;
					var value = outputType.GetField("Item1")?.GetValue(output)
						?? outputType.GetProperty("Value")?.GetValue(output);
					outputs.Add(new TrackedOutput(pair.Key, stepName, reason, value?.GetType().FullName ?? "null", value));
				}
			}
		}

		return outputs;
	}

	private readonly record struct TrackedOutput(string Step, string Name, string Reason, string ValueType, object? Value);
}
