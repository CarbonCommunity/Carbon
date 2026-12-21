using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	private sealed class FerriteRefsLoadContext : AssemblyLoadContext
	{
		private readonly string _directory;

		public FerriteRefsLoadContext(string directory)
			: base("FerriteLifecycleTestContext", isCollectible: false)
		{
			_directory = directory;
		}

		protected override Assembly? Load(AssemblyName assemblyName)
		{
			var path = Path.Combine(_directory, assemblyName.Name + ".dll");
			return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
		}
	}

	private static bool TryGetFerriteRefsDirectory(out string directory)
	{
		directory = Environment.GetEnvironmentVariable("FERRITE_REFS_DIR") ?? string.Empty;
		return !string.IsNullOrWhiteSpace(directory)
			&& Environment.Version.Major >= 11
			&& File.Exists(Path.Combine(directory, "Ferrite.Engine.dll"));
	}

	private static byte[] CompileAgainstRealFerrite(string assemblyName, string source, string refsDirectory, out string generatedSource)
	{
		var enginePath = Path.Combine(refsDirectory, "Ferrite.Engine.dll");
		var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
		var references = References
			.Append(MetadataReference.CreateFromFile(enginePath))
			.Append(MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "System.Runtime.dll")))
			.ToArray();
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			assemblyName,
			new[] { CSharpSyntaxTree.ParseText(source, parseOptions, "RealRuntime.cs") },
			references,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		var inputErrors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(inputErrors.Count == 0, string.Join(Environment.NewLine, inputErrors));

		var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);
		Assert.Empty(generatorDiagnostics.Where(x => x.Severity == DiagnosticSeverity.Error));
		var outputErrors = outputCompilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(outputErrors.Count == 0, string.Join(Environment.NewLine, outputErrors));

		generatedSource = string.Join("\n", GeneratedTrees(outputCompilation).Select(x => x.ToString()));
		using var stream = new MemoryStream();
		var emit = outputCompilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
		return stream.ToArray();
	}

	private static byte[] CompilePlainAgainstRealFerrite(string assemblyName, string source, string refsDirectory)
	{
		var enginePath = Path.Combine(refsDirectory, "Ferrite.Engine.dll");
		var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
		var references = References
			.Append(MetadataReference.CreateFromFile(enginePath))
			.Append(MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "System.Runtime.dll")))
			.ToArray();
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			assemblyName,
			new[] { CSharpSyntaxTree.ParseText(source, parseOptions, "Plain.cs") },
			references,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		var errors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
		using var stream = new MemoryStream();
		var emit = compilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
		return stream.ToArray();
	}

	private static object CreateRealTable(Assembly assembly, Type providerType, string componentTypeName)
	{
		var provider = Activator.CreateInstance(providerType, nonPublic: true)!;
		var create = providerType.GetMethod("Create")!;
		var type = assembly.GetType(componentTypeName, throwOnError: true)!;
		return create.Invoke(provider, new object?[] { type })!;
	}

	private static object CreateRealReflectionTable(Assembly engineAssembly, Type componentType)
	{
		var reflectionType = engineAssembly.GetType("Ferrite.Lifecycle.ReflectionScriptType", throwOnError: true)!;
		return Activator.CreateInstance(
			reflectionType,
			BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
			null,
			new object[] { componentType },
			null)!;
	}

	private static object InvokeReal(object target, string methodName, params object?[] arguments)
	{
		var method = target.GetType().GetMethod(
			methodName,
			BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
			null,
			arguments.Select(x => x?.GetType() ?? typeof(object)).ToArray(),
			null);
		if (method == null)
		{
			method = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				.First(x => x.Name == methodName && x.GetParameters().Length == arguments.Length);
		}
		return method.Invoke(target, arguments)!;
	}

	private static object InvokeRealMessage(object table, object target, string message)
	{
		var method = table.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
			.First(x => x.Name == "Invoke" && x.GetParameters().Length == 2);
		var messageValue = Enum.Parse(method.GetParameters()[1].ParameterType, message);
		return method.Invoke(table, new[] { target, messageValue })!;
	}

	[Fact]
	public void GeneratedDispatchMatchesRealFerriteReflectionRuntime()
	{
		if (!TryGetFerriteRefsDirectory(out var refsDirectory))
		{
			return;
		}

		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace RealTests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class RealBase : MonoBehaviour
				{
					public void Awake() { Tracker.Log.Add("base-awake"); }
					protected virtual void Update() { Tracker.Log.Add("base-update"); }
					private void OnEnable() { Tracker.Log.Add("base-enable"); }
					public void Echo(int value) { Tracker.Log.Add("echo-int:" + value); }
				}

				public class RealDerived : RealBase
				{
					protected override void Update() { Tracker.Log.Add("derived-update"); }
					private void LateUpdate() { Tracker.Log.Add("derived-late"); }
					private void OnDisable() { Tracker.Log.Add("derived-disable"); }
					public void Echo(string value) { Tracker.Log.Add("echo-string:" + value); }
					private void Take(params object[] values) { Tracker.Log.Add("params:" + values.Length); }
				}
			}
			""";
		const string assemblyName = "RealFerriteDifferential_" + "00000000000000000000000000000001";
		var bytes = CompileAgainstRealFerrite(assemblyName, source, refsDirectory, out var generatedSource);
		Assert.Contains("RealTests.RealDerived", generatedSource);

		var context = new FerriteRefsLoadContext(refsDirectory);
		var engine = context.LoadFromAssemblyPath(Path.Combine(refsDirectory, "Ferrite.Engine.dll"));
		var assembly = context.LoadFromStream(new MemoryStream(bytes));
		var componentType = assembly.GetType("RealTests.RealDerived", throwOnError: true)!;
		var providerType = assembly.GetType("Ferrite.Generated.Lifecycle.ScriptTables", throwOnError: true)!;
		var generated = CreateRealTable(assembly, providerType, "RealTests.RealDerived");
		var reflection = CreateRealReflectionTable(engine, componentType);

		Assert.Equal(
			Convert.ToUInt32(reflection.GetType().GetProperty("Messages")!.GetValue(reflection)),
			Convert.ToUInt32(generated.GetType().GetProperty("Messages")!.GetValue(generated)));
		Assert.Equal(
			reflection.GetType().GetProperty("CanCreate")!.GetValue(reflection),
			generated.GetType().GetProperty("CanCreate")!.GetValue(generated));
		Assert.Equal(
			reflection.GetType().GetProperty("DefaultOrder")!.GetValue(reflection),
			generated.GetType().GetProperty("DefaultOrder")!.GetValue(generated));

		var trackerLog = (List<string>)assembly.GetType("RealTests.Tracker", throwOnError: true)!
			.GetField("Log")!
			.GetValue(null)!;
		var generatedTrace = RunRealScenario(generated, componentType, trackerLog);
		var reflectionTrace = RunRealScenario(reflection, componentType, trackerLog);
		Assert.Equal(reflectionTrace, generatedTrace);
		Assert.True(generatedTrace.Any(x => x.Contains("derived-update", StringComparison.Ordinal)), string.Join("\n", generatedTrace) + "\n--- generated ---\n" + generatedSource);
		Assert.Contains(generatedTrace, x => x.Contains("base-enable", StringComparison.Ordinal));
		Assert.Contains(generatedTrace, x => x.Contains("echo-int:7", StringComparison.Ordinal));
		Assert.Contains(generatedTrace, x => x.Contains("params:1", StringComparison.Ordinal));
	}

	private static string[] RunRealScenario(object table, Type componentType, List<string> trackerLog)
	{
		trackerLog.Clear();
		var target = Activator.CreateInstance(componentType)!;
		var trace = new List<string>();
		foreach (var message in new[]
		{
			"Awake", "OnEnable", "Start", "OnDisable", "OnDestroy", "OnApplicationQuit"
		})
		{
			InvokeRealMessage(table, target, message);
			trace.Add(message + ":" + string.Join(",", trackerLog));
			trackerLog.Clear();
		}

		foreach (var update in new[] { "UpdateOne", "LateUpdateOne", "FixedUpdateOne" })
		{
			InvokeReal(table, update, target);
			trace.Add(update + ":" + string.Join(",", trackerLog));
			trackerLog.Clear();
		}

		foreach (var (name, value) in new (string, object?)[] { ("Echo", 7), ("Echo", "x"), ("Take", 7), ("Echo", null) })
		{
			var sendArgs = new object?[] { target, name, value, false };
			var send = table.GetType().GetMethod("Send", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
			var result = (bool)send.Invoke(table, sendArgs)!;
			trace.Add($"Send:{name}:{result}:{sendArgs[3]}:{string.Join(",", trackerLog)}");
			trackerLog.Clear();
			var messageResult = table.GetType().GetMethod("SendMessage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
				.Invoke(table, new[] { target, name, value });
			trace.Add($"SendMessage:{name}:{messageResult}:{string.Join(",", trackerLog)}");
			trackerLog.Clear();
		}

		return trace.ToArray();
	}

	[Fact]
	public void RealScriptRegistrySelectsProvidersAndHandlesForgetForReload()
	{
		if (!TryGetFerriteRefsDirectory(out var refsDirectory))
		{
			return;
		}

		const string sourceTemplate = """
			using System.Collections.Generic;
			using Ferrite;

			namespace RealRegistry
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }
				public class Component__SUFFIX__ : MonoBehaviour { public void Update() { Tracker.Log.Add("update"); } }
			}
			""";
		var firstBytes = CompileAgainstRealFerrite(
			"RealRegistryFirst_" + "00000000000000000000000000000001",
			sourceTemplate.Replace("__SUFFIX__", "First"),
			refsDirectory,
			out _);
		var secondBytes = CompileAgainstRealFerrite(
			"RealRegistrySecond_" + "00000000000000000000000000000002",
			sourceTemplate.Replace("__SUFFIX__", "Second"),
			refsDirectory,
			out _);
		var duplicateA = CompileAgainstRealFerrite(
			"RealRegistryDupA_" + "00000000000000000000000000000003",
			sourceTemplate.Replace("__SUFFIX__", "Dup"),
			refsDirectory,
			out _);
		var duplicateB = CompileAgainstRealFerrite(
			"RealRegistryDupB_" + "00000000000000000000000000000004",
			sourceTemplate.Replace("__SUFFIX__", "Dup"),
			refsDirectory,
			out _);
		var fallbackBytes = CompilePlainAgainstRealFerrite(
			"RealRegistryFallback_" + "00000000000000000000000000000005",
			"""
			using Ferrite;
			namespace RealRegistry
			{
				public class FallbackComponent : MonoBehaviour { public void Update() { } }
			}
			""",
			refsDirectory);

		var context = new FerriteRefsLoadContext(refsDirectory);
		var engine = context.LoadFromAssemblyPath(Path.Combine(refsDirectory, "Ferrite.Engine.dll"));
		var registryType = engine.GetType("Ferrite.Lifecycle.ScriptRegistry", throwOnError: true)!;
		var forMethod = registryType.GetMethod("For", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
		var forgetMethod = registryType.GetMethod("ForgetForReload", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
		var firstAssembly = context.LoadFromStream(new MemoryStream(firstBytes));
		var secondAssembly = context.LoadFromStream(new MemoryStream(secondBytes));
		var dupAAssembly = context.LoadFromStream(new MemoryStream(duplicateA));
		var dupBAssembly = context.LoadFromStream(new MemoryStream(duplicateB));
		var fallbackAssembly = context.LoadFromStream(new MemoryStream(fallbackBytes));
		var firstType = firstAssembly.GetType("RealRegistry.ComponentFirst", throwOnError: true)!;
		var secondType = secondAssembly.GetType("RealRegistry.ComponentSecond", throwOnError: true)!;
		var dupAType = dupAAssembly.GetType("RealRegistry.ComponentDup", throwOnError: true)!;
		var dupBType = dupBAssembly.GetType("RealRegistry.ComponentDup", throwOnError: true)!;
		var fallbackType = fallbackAssembly.GetType("RealRegistry.FallbackComponent", throwOnError: true)!;

		var firstSelected = forMethod.Invoke(null, new object[] { firstType })!;
		var secondSelected = forMethod.Invoke(null, new object[] { secondType })!;
		var dupASelected = forMethod.Invoke(null, new object[] { dupAType })!;
		var dupBSelected = forMethod.Invoke(null, new object[] { dupBType })!;
		Assert.Same(firstType, firstSelected.GetType().GetProperty("Type")!.GetValue(firstSelected));
		Assert.Same(secondType, secondSelected.GetType().GetProperty("Type")!.GetValue(secondSelected));
		Assert.Same(dupAType, dupASelected.GetType().GetProperty("Type")!.GetValue(dupASelected));
		Assert.Same(dupBType, dupBSelected.GetType().GetProperty("Type")!.GetValue(dupBSelected));
		Assert.NotEqual("Ferrite.Lifecycle.ReflectionScriptType", firstSelected.GetType().FullName);
		Assert.NotEqual("Ferrite.Lifecycle.ReflectionScriptType", dupASelected.GetType().FullName);
		var fallbackSelected = forMethod.Invoke(null, new object[] { fallbackType })!;
		Assert.Equal("Ferrite.Lifecycle.ReflectionScriptType", fallbackSelected.GetType().FullName);
		Assert.Same(fallbackType, fallbackSelected.GetType().GetProperty("Type")!.GetValue(fallbackSelected));

		forgetMethod.Invoke(null, null);
		var firstAfterReload = forMethod.Invoke(null, new object[] { firstType })!;
		Assert.Same(firstType, firstAfterReload.GetType().GetProperty("Type")!.GetValue(firstAfterReload));
		Assert.NotSame(firstSelected, firstAfterReload);
		Assert.NotSame(dupASelected, forMethod.Invoke(null, new object[] { dupAType }));

		Parallel.For(0, 24, i =>
		{
			var type = i % 2 == 0 ? firstType : dupBType;
			var selected = forMethod.Invoke(null, new object[] { type })!;
			Assert.Same(type, selected.GetType().GetProperty("Type")!.GetValue(selected));
		});
	}
}
