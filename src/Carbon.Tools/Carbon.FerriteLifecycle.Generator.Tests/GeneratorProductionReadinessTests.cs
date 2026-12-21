using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	[Fact]
	public void RealPluginFallbackCorpusIsClassifiedAndMonitored()
	{
		var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "RealPluginCorpus.cs"));
		var (generated, generatedSource, _) = Build(source);

		Assert.NotNull(generated.Table("Tests.RealPlugins.VisibleComponent"));

		var fallbackTypes = new[]
		{
			"Tests.RealPlugins.HazedBox+SkinSetHandler",
			"Tests.RealPlugins.HazedBox+SprayCanWatcher",
			"Tests.RealPlugins.ImageLibrary+ImageAssets",
			"Tests.RealPlugins.SignArtist+ImageDownloader",
			"Tests.RealPlugins.Telekinesis+TelekinesisComponent"
		};
		foreach (var typeName in fallbackTypes)
		{
			Assert.Null(generated.Table(typeName));
		}

		Assert.DoesNotContain("SkinSetHandler", generatedSource);
		Assert.DoesNotContain("SprayCanWatcher", generatedSource);
		Assert.DoesNotContain("ImageAssets", generatedSource);
		Assert.DoesNotContain("ImageDownloader", generatedSource);
		Assert.DoesNotContain("TelekinesisComponent", generatedSource);

		var skipped = generated.GeneratorDiagnostics.Where(x => x.Id == "FER3002").ToList();
		Assert.Equal(5, skipped.Count);
		Assert.All(skipped, x => Assert.Equal(DiagnosticSeverity.Warning, x.Severity));
		Assert.Contains(skipped, x => x.GetMessage().Contains("SkinSetHandler", StringComparison.Ordinal) && x.GetMessage().Contains("not accessible", StringComparison.Ordinal));
		Assert.Contains(skipped, x => x.GetMessage().Contains("SprayCanWatcher", StringComparison.Ordinal) && x.GetMessage().Contains("not accessible", StringComparison.Ordinal));
		Assert.Contains(skipped, x => x.GetMessage().Contains("ImageAssets", StringComparison.Ordinal) && x.GetMessage().Contains("dispatch signature", StringComparison.Ordinal));
		Assert.Contains(skipped, x => x.GetMessage().Contains("ImageDownloader", StringComparison.Ordinal) && x.GetMessage().Contains("dispatch signature", StringComparison.Ordinal));
		Assert.Contains(skipped, x => x.GetMessage().Contains("TelekinesisComponent", StringComparison.Ordinal) && x.GetMessage().Contains("not accessible", StringComparison.Ordinal));

		var hotFallback = generated.GeneratorDiagnostics.Where(x => x.Id == "FER3003").ToList();
		var warning = Assert.Single(hotFallback);
		Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
		Assert.Contains("SprayCanWatcher", warning.GetMessage());
		Assert.Contains("LateUpdate", warning.GetMessage());
		Assert.DoesNotContain(generated.GeneratorDiagnostics, x => x.Severity == DiagnosticSeverity.Error);
		Assert.DoesNotContain(generated.GeneratorDiagnostics, x => x.Id == "FER3001");
	}

	[Fact]
	public void PartialComponentWhoseBaseListIsNotInTheFirstPartStillGetsATable()
	{
		const string source = """
			using Ferrite;

			namespace Tests
			{
				public partial class SplitComponent
				{
					public void Awake() { }
				}

				public partial class SplitComponent : MonoBehaviour
				{
					public void Update() { }
				}
			}
			""";

		var (generated, generatedSource, _) = Build(source);

		Assert.NotNull(generated.Table("Tests.SplitComponent"));
		Assert.Contains("SplitComponent", generatedSource);
		Assert.DoesNotContain(generated.GeneratorDiagnostics, x => x.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void ChangingOneTypeMarksOnlyThatTableIncrementalOutputModified()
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
		const string gammaSource = """
			using Ferrite;

			namespace Tests
			{
				public class Gamma : MonoBehaviour { public void Start() { } }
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
		var gammaTree = CSharpSyntaxTree.ParseText(gammaSource, parseOptions, "Gamma.cs");
		var compilation = CSharpCompilation.Create(
			"IncrementalOneType_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, alphaTree, betaTree, gammaTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable));

		GeneratorDriver driver = CreateTrackingDriver(parseOptions);
		driver = driver.RunGenerators(compilation);
		var first = TrackedOutputs(driver);
		Assert.Contains(first.Where(x => x.Step == "LifecycleTables"), x => x.Reason == "New");

		var changedBetaTree = CSharpSyntaxTree.ParseText(changedBetaSource, parseOptions, "Beta.cs");
		driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(betaTree, changedBetaTree));
		var second = TrackedOutputs(driver);

		var tableOutputs = second.Where(x => x.Step == "LifecycleTables").ToList();
		Assert.Single(tableOutputs, x => x.Reason == "Modified" && TrackedTypeName(x) == "Tests.Beta");
		Assert.DoesNotContain(tableOutputs, x => x.Reason == "Modified" && TrackedTypeName(x) != "Tests.Beta");
		Assert.DoesNotContain(tableOutputs, x => TrackedTypeName(x) is "Tests.Alpha" or "Tests.Gamma" && x.Reason is "Modified" or "New");
		Assert.Contains(tableOutputs, x => TrackedTypeName(x) == "Tests.Alpha" && x.Reason is "Cached" or "Unchanged");
		Assert.Contains(tableOutputs, x => TrackedTypeName(x) == "Tests.Gamma" && x.Reason is "Cached" or "Unchanged");

		var registrationOutputs = second.Where(x => x.Step == "LifecycleRegistrations").ToList();
		Assert.DoesNotContain(registrationOutputs, x => x.Reason is "Modified" or "New");
	}

	[Fact]
	public void AddingAndRemovingOneTypeKeepsUnrelatedIncrementalOutputsCached()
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
		const string addedSource = """
			using Ferrite;

			namespace Tests
			{
				public class Added : MonoBehaviour { public void Start() { } }
			}
			""";

		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var alphaTree = CSharpSyntaxTree.ParseText(alphaSource, parseOptions, "Alpha.cs");
		var betaTree = CSharpSyntaxTree.ParseText(betaSource, parseOptions, "Beta.cs");
		var compilation = CSharpCompilation.Create(
			"IncrementalAddRemove_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, alphaTree, betaTree },
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable));

		GeneratorDriver driver = CreateTrackingDriver(parseOptions);
		driver = driver.RunGenerators(compilation);
		var first = GeneratedSources(driver);
		Assert.Equal(3, first.Count);

		var addedTree = CSharpSyntaxTree.ParseText(addedSource, parseOptions, "Added.cs");
		driver = driver.RunGenerators(compilation.AddSyntaxTrees(addedTree));
		var withAdded = TrackedOutputs(driver);
		var addedTables = withAdded.Where(x => x.Step == "LifecycleTables").ToList();
		Assert.Single(addedTables, x => x.Reason == "New" && TrackedTypeName(x) == "Tests.Added");
		Assert.DoesNotContain(addedTables, x => TrackedTypeName(x) is "Tests.Alpha" or "Tests.Beta" && x.Reason is "Modified" or "New");
		var addedRegistrations = withAdded.Where(x => x.Step == "LifecycleRegistrations").ToList();
		Assert.Single(addedRegistrations, x => x.Reason == "New" && TrackedTypeName(x) == "Tests.Added");
		Assert.DoesNotContain(addedRegistrations, x => TrackedTypeName(x) is "Tests.Alpha" or "Tests.Beta" && x.Reason is "Modified" or "New");

		driver = driver.RunGenerators(compilation);
		var removed = TrackedOutputs(driver);
		var removedTables = removed.Where(x => x.Step == "LifecycleTables").ToList();
		Assert.DoesNotContain(removedTables, x => TrackedTypeName(x) is "Tests.Alpha" or "Tests.Beta" && x.Reason is "Modified" or "New");
		Assert.Contains(removedTables, x => x.Reason == "Removed");
	}

	private static string? TrackedTypeName(TrackedOutput output)
	{
		if (output.Value == null)
		{
			return null;
		}

		var typeName = output.Value.GetType().GetProperty("TypeName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(output.Value)?.ToString();
		return typeName != null && typeName.StartsWith("global::", StringComparison.Ordinal)
			? typeName.Substring("global::".Length)
			: typeName;
	}
}
