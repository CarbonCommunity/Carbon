using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	private sealed record PropertyRun(string[] Files, string Source, Diagnostic[] Diagnostics, Compilation Output);

	private static void ForEachPropertySeed(string name, int count, Action<int, Random> body)
	{
		for (var seed = 1; seed <= count; seed++)
		{
			try
			{
				body(seed, new Random(seed));
			}
			catch (Exception exception)
			{
				throw new InvalidOperationException($"{name} failed at seed {seed}: {exception.Message}", exception);
			}
		}
	}

	private static PropertyRun RunPropertyGenerator(IEnumerable<string> sources)
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var trees = new List<SyntaxTree>
		{
			CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs")
		};
		var index = 0;
		foreach (var source in sources)
		{
			trees.Add(CSharpSyntaxTree.ParseText(source, parseOptions, "Property" + index++ + ".cs"));
		}

		var compilation = CSharpCompilation.Create(
			"Property_" + Guid.NewGuid().ToString("N"),
			trees,
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		var inputErrors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(inputErrors.Count == 0, string.Join(Environment.NewLine, inputErrors));

		var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
		var outputTrees = GeneratedTrees(outputCompilation);
		return new PropertyRun(
			outputTrees.Select(x => x.FilePath).ToArray(),
			string.Join("\n", outputTrees.Select(x => x.ToString())),
			diagnostics.ToArray(),
			outputCompilation);
	}

	private static void AssertPropertyGeneratedCompiles(PropertyRun run)
	{
		var errors = run.Output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
	}

	private static Dictionary<string, string> PropertyFiles(PropertyRun run)
	{
		return run.Output.SyntaxTrees
			.Where(x => x.FilePath.Contains("FerriteLifecycle", StringComparison.Ordinal))
			.ToDictionary(
				x => Path.GetFileName(x.FilePath),
				x => x.ToString(),
				StringComparer.Ordinal);
	}

	private static string Identifier(Random random, string prefix)
	{
		var alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_";
		var builder = new StringBuilder(prefix);
		for (var i = 0; i < 4; i++)
		{
			builder.Append(alphabet[random.Next(alphabet.Length)]);
		}
		return builder.ToString();
	}

	[Fact]
	public void GeneratedOutputIsDeterministicAndNamesCollisionFree()
	{
		ForEachPropertySeed(nameof(GeneratedOutputIsDeterministicAndNamesCollisionFree), 9, (seed, random) =>
		{
			var builder = new StringBuilder();
			builder.AppendLine("using Ferrite;");
			builder.AppendLine("namespace Properties {");
			var expectedTypes = new HashSet<string>(StringComparer.Ordinal);
			for (var i = 0; i < 5; i++)
			{
				var outer = Identifier(random, "Outer");
				var inner = Identifier(random, "Inner");
				var normal = outer + "_" + inner;
				builder.AppendLine($"\tpublic class {normal} : MonoBehaviour {{ public void Update() {{ }} }}");
				builder.AppendLine($"\tpublic class {outer} {{ public class {inner} : MonoBehaviour {{ public void Awake() {{ }} }} }}");
				expectedTypes.Add($"global::Properties.{normal}");
				expectedTypes.Add($"global::Properties.{outer}.{inner}");
			}
			builder.AppendLine("}");

			var source = builder.ToString();
			var first = RunPropertyGenerator(new[] { source });
			var second = RunPropertyGenerator(new[] { source });

			Assert.Equal(first.Files, second.Files);
			Assert.Equal(first.Source, second.Source);
			Assert.Equal(
				first.Diagnostics.Select(x => x.Id + ":" + x.Location.SourceSpan + ":" + x.GetMessage()),
				second.Diagnostics.Select(x => x.Id + ":" + x.Location.SourceSpan + ":" + x.GetMessage()));
			Assert.Equal(2 * 5 + 1, first.Files.Length);
			Assert.Equal(first.Files.Length, first.Files.Distinct(StringComparer.Ordinal).Count());
			Assert.DoesNotContain(first.Diagnostics, x => x.Severity == DiagnosticSeverity.Error);
			Assert.All(expectedTypes, typeName => Assert.Contains(typeName, first.Source));
		});
	}

	[Fact]
	public void ProviderManifestIsSortedUniqueAndMatchesSupportedTypes()
	{
		ForEachPropertySeed(nameof(ProviderManifestIsSortedUniqueAndMatchesSupportedTypes), 9, (seed, random) =>
		{
			var builder = new StringBuilder();
			builder.AppendLine("using Ferrite;");
			builder.AppendLine("namespace Properties {");
			var supported = new List<string>();
			for (var i = 0; i < 6; i++)
			{
				if (random.Next(3) == 0)
				{
					builder.AppendLine($"\tpublic class Host{i} {{ private class Nested{i} : MonoBehaviour {{ public void Update() {{ }} }} }}");
					continue;
				}

				var outer = Identifier(random, "Outer");
				var inner = Identifier(random, "Inner");
				builder.AppendLine($"\tpublic class {outer} {{ public class {inner} : MonoBehaviour {{ public void Update() {{ }} }} }}");
				supported.Add($"global::Properties.{outer}.{inner}");
			}
			builder.AppendLine("}");

			var run = RunPropertyGenerator(new[] { builder.ToString() });
			var providerTrees = run.Output.SyntaxTrees
				.Where(x => x.FilePath.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal))
				.ToList();
			if (supported.Count == 0)
			{
				Assert.Empty(providerTrees);
				return;
			}
			var providerTree = Assert.Single(providerTrees);
			var matches = Regex.Matches(providerTree.ToString(), @"\[typeof\((global::[^)]+)\)\] =");
			var registrations = matches.Select(x => x.Groups[1].Value).ToList();

			Assert.Equal(registrations.Count, registrations.Distinct(StringComparer.Ordinal).Count());
			Assert.Equal(registrations.OrderBy(x => x, StringComparer.Ordinal), registrations);
			Assert.All(supported, typeName => Assert.Contains(typeName, registrations));
			Assert.Equal(supported.Count, registrations.Count);
		});
	}

	[Fact]
	public void RandomUnsupportedCorpusEmitsConsistentFallbackDiagnostics()
	{
		ForEachPropertySeed(nameof(RandomUnsupportedCorpusEmitsConsistentFallbackDiagnostics), 9, (seed, random) =>
		{
			var builder = new StringBuilder();
			builder.AppendLine("using System.Collections;");
			builder.AppendLine("using Ferrite;");
			builder.AppendLine("namespace Properties {");
			var skipped = 0;
			var hot = 0;
			var valid = 0;
			for (var i = 0; i < 6; i++)
			{
				var name = "Type" + i;
				switch (random.Next(5))
				{
					case 0:
						builder.AppendLine($"\tpublic class {name} : MonoBehaviour {{ public void Update() {{ }} }}");
						valid++;
						break;
					case 1:
						builder.AppendLine($"\tpublic class Host{i} {{ private class {name} : MonoBehaviour {{ public void Update() {{ }} }} }}");
						skipped++;
						hot++;
						break;
					case 2:
						builder.AppendLine($"\tpublic class {name} : MonoBehaviour {{ private class Payload {{ }} private void Take(Payload value) {{ }} }}");
						skipped++;
						break;
					case 3:
						builder.AppendLine($"\tpublic class {name}<T> : MonoBehaviour {{ public void Awake() {{ }} }}");
						skipped++;
						break;
					default:
						builder.AppendLine($"\tpublic class {name} : MonoBehaviour {{ private IEnumerator Start() {{ yield break; }} }}");
						valid++;
						break;
				}
			}
			builder.AppendLine("}");

			var run = RunPropertyGenerator(new[] { builder.ToString() });
			AssertPropertyGeneratedCompiles(run);
			Assert.DoesNotContain(run.Diagnostics, x => x.Id == "FER3001");
			Assert.Equal(skipped, run.Diagnostics.Count(x => x.Id == "FER3002"));
			Assert.Equal(hot, run.Diagnostics.Count(x => x.Id == "FER3003"));
			Assert.Equal(valid == 0 ? 0 : valid + 1, run.Files.Length);
			Assert.Equal(run.Files.Length, run.Files.Distinct(StringComparer.Ordinal).Count());
		});
	}

	[Fact]
	public void RandomSupportedComponentCombinationsAlwaysCompile()
	{
		var callbacks = new[]
		{
			"public void Awake() { }",
			"private void OnEnable() { }",
			"internal void Update() { }",
			"private void LateUpdate() { }",
			"public void FixedUpdate() { }",
			"private void OnDestroy() { }",
			"public void OnCollisionEnter(Ferrite.Collision collision) { }",
			"private void OnTriggerEnter(Ferrite.Collider collider) { }"
		};
		var starts = new[]
		{
			"protected void Start() { }",
			"public System.Collections.IEnumerator Start() { yield break; }"
		};
		var dispatches = new[]
		{
			"public void Take(int value) { }",
			"private void Take(string value) { }",
			"internal void Take(object value) { }",
			"public void Take(params object[] values) { }",
			"public void Take(int? value) { }"
		};

		ForEachPropertySeed(nameof(RandomSupportedComponentCombinationsAlwaysCompile), 9, (seed, random) =>
		{
			var builder = new StringBuilder();
			builder.AppendLine("using System.Collections;");
			builder.AppendLine("using Ferrite;");
			builder.AppendLine("namespace Properties {");
			builder.AppendLine($"\tpublic class Other{seed} : MonoBehaviour {{ public void Awake() {{ }} }}");
			for (var i = 0; i < 4; i++)
			{
				var name = "Component" + i + "_" + seed;
				var attributes = new List<string>();
				if (random.Next(2) == 0)
				{
					attributes.Add($"[DefaultExecutionOrder({random.Next(-100, 100)})]");
				}
				if (random.Next(2) == 0)
				{
					attributes.Add("[DisallowMultipleComponent]");
				}
				if (random.Next(3) == 0)
				{
					attributes.Add($"[RequireComponent(typeof(Other{seed}))]");
				}

				foreach (var attribute in attributes)
				{
					builder.Append('\t').AppendLine(attribute);
				}
				builder.AppendLine($"\tpublic class {name} : MonoBehaviour {{");
				var chosen = callbacks.OrderBy(_ => random.Next()).Take(random.Next(0, 4)).ToList();
				foreach (var callback in chosen)
				{
					builder.Append("\t\t").AppendLine(callback);
				}
				if (random.Next(3) != 0)
				{
					builder.Append("\t\t").AppendLine(starts[random.Next(starts.Length)]);
				}
				if (random.Next(2) == 0)
				{
					foreach (var dispatch in dispatches.OrderBy(_ => random.Next()).Take(random.Next(1, 3)))
					{
						builder.Append("\t\t").AppendLine(dispatch);
					}
				}
				builder.AppendLine("\t}");
			}
			builder.AppendLine("}");

			var run = RunPropertyGenerator(new[] { builder.ToString() });
			AssertPropertyGeneratedCompiles(run);
			Assert.DoesNotContain(run.Diagnostics, x => x.Id is "FER3001" or "FER3002" or "FER3003");
		});
	}

	[Fact]
	public void RandomOverloadAndHierarchyScenariosMatchReflection()
	{
		var pool = new[]
		{
			"public void Take(int value) { Tracker.Log.Add(\"int\"); }",
			"public void Take(string value) { Tracker.Log.Add(\"string\"); }",
			"public void Take(object value) { Tracker.Log.Add(\"object\"); }",
			"public void Take(int? value) { Tracker.Log.Add(\"nullable\"); }",
			"public void Take(params object[] values) { Tracker.Log.Add(\"params\"); }",
			"private void Take(long value) { Tracker.Log.Add(\"long\"); }",
			"public void Take(Tests.Shape value) { Tracker.Log.Add(\"shape\"); }"
		};

		ForEachPropertySeed(nameof(RandomOverloadAndHierarchyScenariosMatchReflection), 6, (seed, random) =>
		{
			var baseMethods = pool.OrderBy(_ => random.Next()).Take(random.Next(1, 4)).ToList();
			var derivedMethods = pool.OrderBy(_ => random.Next()).Take(random.Next(1, 4)).ToList();
			var source = new StringBuilder();
			source.AppendLine("using System.Collections.Generic;");
			source.AppendLine("using Ferrite;");
			source.AppendLine("using Ferrite.Lifecycle;");
			source.AppendLine("namespace Tests {");
			source.AppendLine("\tpublic static class Tracker { public static List<string> Log = new List<string>(); }");
			source.AppendLine("\tpublic class Shape { }");
			source.AppendLine("\tpublic class Base : MonoBehaviour {");
			source.AppendLine("\t\tpublic void Awake() { Tracker.Log.Add(\"awake\"); }");
			foreach (var method in baseMethods)
			{
				source.Append("\t\t").AppendLine(method);
			}
			source.AppendLine("\t}");
			source.AppendLine("\tpublic class Derived : Base {");
			source.AppendLine("\t\tpublic void OnEnable() { Tracker.Log.Add(\"enable\"); }");
			foreach (var method in derivedMethods)
			{
				source.Append("\t\t").AppendLine(method);
			}
			source.AppendLine("\t}");
			source.AppendLine("}");

			AssertParity(source.ToString(), "Tests.Derived", (table, results) =>
			{
				var target = table.CreateInstance("Tests.Derived");
				table.InvokeMessage(target, "Awake");
				table.InvokeMessage(target, "OnEnable");
				results.Add("update:" + table.Send(target, "Take", 5, out var called) + ":" + called);
				results.Add("update-msg:" + table.SendMessage(target, "Take", 5));
				results.Add("null:" + table.Send(target, "Take", null, out called) + ":" + called);
				results.Add("null-msg:" + table.SendMessage(target, "Take", null));
				results.Add("string:" + table.Send(target, "Take", "x", out called) + ":" + called);
				results.Add("string-msg:" + table.SendMessage(target, "Take", "x"));
				results.Add("long:" + table.Send(target, "Take", 123L, out called) + ":" + called);
				results.Add("long-msg:" + table.SendMessage(target, "Take", 123L));
				results.Add("shape:" + table.SendMessage(target, "Take", table.CreateInstance("Tests.Shape")));
			});
		});
	}

	[Fact]
	public void MetamorphicUnrelatedEditsPreserveGeneratedOutput()
	{
		ForEachPropertySeed(nameof(MetamorphicUnrelatedEditsPreserveGeneratedOutput), 7, (seed, random) =>
		{
			var className = "Component" + seed;
			var baseSource = $$"""
				using Ferrite;
				namespace Properties
				{
					public class {{className}} : MonoBehaviour
					{
						public void Awake() { int value = {{seed}}; }
						public void Take(int value) { int result = value + {{seed}}; }
						public static void StaticHelper() { int value = {{seed}}; }
						public void GenericHelper<T>(T value) { }
					}
				}
				""";
			var baseline = PropertyFiles(RunPropertyGenerator(new[] { baseSource }));

			var variants = new[]
			{
				baseSource + "\nnamespace Properties { public class Unrelated" + seed + " { public int Value => " + seed + "; } }",
				baseSource.Replace("int value = " + seed, "int value = " + (seed + 1)),
				baseSource.Replace("StaticHelper", "RenamedStaticHelper"),
				baseSource.Replace("GenericHelper", "RenamedGenericHelper"),
				baseSource + "\nnamespace Properties { public class Generic" + seed + "<T> { public void Method(T value) { } } }"
			};

			foreach (var variant in variants)
			{
				var changed = PropertyFiles(RunPropertyGenerator(new[] { variant }));
				Assert.Equal(baseline.Keys.OrderBy(x => x, StringComparer.Ordinal), changed.Keys.OrderBy(x => x, StringComparer.Ordinal));
				foreach (var pair in baseline)
				{
					Assert.Equal(pair.Value, changed[pair.Key]);
				}
			}
		});
	}

	[Fact]
	public void GeneratedFilesCarryCurrentGeneratorVersionMarker()
	{
		const string source = """
			using Ferrite;
			namespace Properties { public class MarkerComponent : MonoBehaviour { public void Update() { } } }
			""";
		var run = RunPropertyGenerator(new[] { source });
		Assert.NotEmpty(run.Files);
		Assert.All(
			run.Output.SyntaxTrees.Where(x => x.FilePath.Contains("FerriteLifecycle", StringComparison.Ordinal)),
			file => Assert.Contains("[GeneratedCode(\"Carbon.FerriteLifecycle.Generator\", \"1.1.0\")]", file.ToString()));
	}

	[Fact]
	public void GeneratedSourceCompilesAcrossLanguageVersionsAndNullableContexts()
	{
		const string source = """
			using Ferrite;
			namespace Properties
			{
				public class NullableComponent : MonoBehaviour
				{
					public void Awake() { }
					public void Take(int value) { }
				}
			}
			""";
		foreach (var languageVersion in new[] { LanguageVersion.CSharp10, LanguageVersion.Latest })
		{
			foreach (var nullable in new[] { NullableContextOptions.Disable, NullableContextOptions.Enable })
			{
				var parseOptions = new CSharpParseOptions(languageVersion);
				var compilation = CSharpCompilation.Create(
					"Nullable_" + languageVersion + "_" + nullable,
					new[]
					{
						CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs"),
						CSharpSyntaxTree.ParseText(source, parseOptions, "Nullable.cs")
					},
					References,
					new CSharpCompilationOptions(
						OutputKind.DynamicallyLinkedLibrary,
						allowUnsafe: true,
						nullableContextOptions: nullable,
						metadataImportOptions: MetadataImportOptions.All));
				Assert.Empty(compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error));
				var driver = CSharpGeneratorDriver.Create(new ISourceGenerator[] { new FerriteLifecycleGenerator().AsSourceGenerator() }, parseOptions: parseOptions);
				driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
				Assert.DoesNotContain(diagnostics, x => x.Severity == DiagnosticSeverity.Error);
				Assert.Empty(output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error));
				using var stream = new MemoryStream();
				var emit = output.Emit(stream);
				Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
			}
		}
	}

	[Fact]
	public void AddingIndependentComponentOnlyChangesProvider()
	{
		ForEachPropertySeed(nameof(AddingIndependentComponentOnlyChangesProvider), 5, (seed, random) =>
		{
			var alpha = $$"""
				using Ferrite;
				namespace Properties
				{
					public class Alpha{{seed}} : MonoBehaviour { public void Update() { } }
				}
				""";
			var beta = $$"""
				using Ferrite;
				namespace Properties
				{
					public class Beta{{seed}} : MonoBehaviour { public void Awake() { } }
				}
				""";
			var first = PropertyFiles(RunPropertyGenerator(new[] { alpha }));
			var second = PropertyFiles(RunPropertyGenerator(new[] { alpha, beta }));

			var alphaTable = first.Keys.Single(x => x.Contains("Alpha", StringComparison.Ordinal));
			var alphaTableSecond = second.Keys.Single(x => x.Contains("Alpha", StringComparison.Ordinal));
			Assert.Equal(first[alphaTable], second[alphaTableSecond]);
			Assert.NotEqual(first["FerriteLifecycleTables.g.cs"], second["FerriteLifecycleTables.g.cs"]);
			Assert.Equal(first.Keys.Count + 1, second.Keys.Count);
		});
	}
}
