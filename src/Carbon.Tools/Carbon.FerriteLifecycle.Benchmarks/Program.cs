using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Carbon.FerriteLifecycle;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Carbon.FerriteLifecycle.Benchmarks;

internal static class Program
{
	private const int TypeCount = 500;
	private const int CreationRounds = 9;
	private const int DispatchRounds = 5;
	private const int UpdateIterations = 2_000_000;
	private const int InvokeIterations = 1_000_000;
	private const int SendMessageIterations = 1_000_000;
	private const int WarmupIterations = 100_000;

	private static readonly string[] LifecycleMessages =
	{
		"Awake",
		"OnEnable",
		"OnDisable",
		"OnDestroy",
		"Start"
	};

	private static int Main(string[] args)
	{
		CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
		var refsDirectory = args.Length > 0
			? args[0]
			: Environment.GetEnvironmentVariable("FERRITE_REFS_DIR");
		if (string.IsNullOrWhiteSpace(refsDirectory))
		{
			Console.Error.WriteLine("Usage: Carbon.FerriteLifecycle.Benchmarks <Ferrite refs directory>");
			Console.Error.WriteLine("   or: set FERRITE_REFS_DIR");
			return 2;
		}

		var enginePath = Path.Combine(refsDirectory, "Ferrite.Engine.dll");
		if (!File.Exists(enginePath))
		{
			Console.Error.WriteLine($"Ferrite.Engine.dll was not found in '{refsDirectory}'.");
			return 2;
		}

		AssemblyLoadContext.Default.Resolving += (_, name) =>
		{
			if (string.IsNullOrEmpty(name.Name))
			{
				return null;
			}

			var candidate = Path.Combine(refsDirectory, name.Name + ".dll");
			return File.Exists(candidate)
				? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate)
				: null;
		};

		var engine = AssemblyLoadContext.Default.LoadFromAssemblyPath(enginePath);
		var source = BuildSource();
		var generated = Compile(source, "Benchmarks.Generated", refsDirectory, enginePath, generated: true);
		var reflection = Compile(source, "Benchmarks.Reflection", refsDirectory, enginePath, generated: false);

		var registry = engine.GetType("Ferrite.Lifecycle.ScriptRegistry", throwOnError: true)!;
		var scriptType = engine.GetType("Ferrite.Lifecycle.ScriptType", throwOnError: true)!;
		var scriptMessage = engine.GetType("Ferrite.Lifecycle.ScriptMessage", throwOnError: true)!;

		var forget = CreateAction(registry.GetMethod("ForgetForReload", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);
		var forType = CreateFor(registry.GetMethod("For", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);

		Console.WriteLine("Ferrite lifecycle benchmark");
		Console.WriteLine($"Refs: {refsDirectory}");
		Console.WriteLine($"Component types: {TypeCount + 1}");
		Console.WriteLine($"Runtime: {Environment.Version}, processors: {Environment.ProcessorCount}");
		Console.WriteLine();

		PrintCompilation("Generated", generated);
		PrintCompilation("Reflection", reflection);
		Console.WriteLine($"Compile overhead: +{generated.CompileMs - reflection.CompileMs:F1} ms ({generated.CompileMs / reflection.CompileMs:F2}x generated cost)");
		Console.WriteLine();

		var generatedTypes = GetTypes(generated.Assembly);
		var reflectionTypes = GetTypes(reflection.Assembly);

		var generatedCreation = BenchmarkCreation("Generated", generatedTypes, forget, forType);
		var reflectionCreation = BenchmarkCreation("Reflection", reflectionTypes, forget, forType);
		Console.WriteLine($"Creation speedup: {reflectionCreation.MedianMs / generatedCreation.MedianMs:F2}x");
		Console.WriteLine($"Allocation delta (generated - reflection): {FormatSigned(generatedCreation.MedianBytes - reflectionCreation.MedianBytes)}");

		object generatedTable;
		object reflectionTable;
		var previousError = Console.Error;
		Console.SetError(TextWriter.Null);
		try
		{
			generatedTable = ResolveTable(generated.Assembly.GetType("Benchmarks.BenchComponent", throwOnError: true)!, forType);
			reflectionTable = ResolveTable(reflection.Assembly.GetType("Benchmarks.BenchComponent", throwOnError: true)!, forType);
		}
		finally
		{
			Console.SetError(previousError);
		}
		var generatedTarget = CreateTarget(generatedTable);
		var reflectionTarget = CreateTarget(reflectionTable);

		foreach (var updateMethod in new[] { "UpdateOne", "FixedUpdateOne", "LateUpdateOne" })
		{
			var generatedUpdate = CreateTableDelegate(generatedTable, scriptType, updateMethod);
			var reflectionUpdate = CreateTableDelegate(reflectionTable, scriptType, updateMethod);
			BenchmarkOperation(updateMethod, generatedUpdate, reflectionUpdate, generatedTarget, reflectionTarget, UpdateIterations);
		}

		foreach (var messageName in LifecycleMessages)
		{
			if (!Enum.IsDefined(scriptMessage, messageName))
			{
				Console.WriteLine();
				Console.WriteLine($"Invoke({messageName}) skipped: message is not present in the runtime.");
				continue;
			}

			var message = Enum.Parse(scriptMessage, messageName);
			var generatedInvoke = CreateInvokeDelegate(generatedTable, scriptType, message);
			var reflectionInvoke = CreateInvokeDelegate(reflectionTable, scriptType, message);
			BenchmarkOperation($"Invoke({messageName})", generatedInvoke, reflectionInvoke, generatedTarget, reflectionTarget, InvokeIterations);
		}

		var sendCases = new (string Label, string Name, object? Value)[]
		{
			("Take(int)", "Take", 5),
			("Take(string)", "Take", "value"),
			("Take(object)", "Take", new object()),
			("Take(params)", "Take", new object[] { 5, "value" }),
			("Take(miss)", "Missing", null)
		};
		foreach (var sendCase in sendCases)
		{
			var generatedSend = CreateSendMessageDelegate(generatedTable, scriptType);
			var reflectionSend = CreateSendMessageDelegate(reflectionTable, scriptType);
			var generatedResult = generatedSend(generatedTarget, sendCase.Name, sendCase.Value);
			var reflectionResult = reflectionSend(reflectionTarget, sendCase.Name, sendCase.Value);
			if (generatedResult != reflectionResult)
			{
				Console.WriteLine();
				Console.WriteLine($"SendMessage({sendCase.Label}) result mismatch: generated={generatedResult}, reflection={reflectionResult}");
			}

			Action<object> generatedAction = _ => { generatedSend(generatedTarget, sendCase.Name, sendCase.Value); };
			Action<object> reflectionAction = _ => { reflectionSend(reflectionTarget, sendCase.Name, sendCase.Value); };
			BenchmarkOperation($"SendMessage({sendCase.Label})", generatedAction, reflectionAction, generatedTarget, reflectionTarget, SendMessageIterations);
		}

		return 0;
	}

	private static void PrintCompilation(string name, CompiledBenchmark compiled)
	{
		Console.WriteLine($"{name,-10}: {compiled.CompileMs,8:F1} ms compile, {compiled.GeneratedFiles,4} generated files, {FormatBytes(compiled.GeneratedSourceBytes),9} source, {FormatBytes(compiled.AssemblyBytes),9} assembly");
	}

	private static CreationSummary BenchmarkCreation(string name, Type[] types, Action forget, Func<Type, object> forType)
	{
		var samples = new List<CreationSample>(CreationRounds);
		var previousOut = Console.Out;
		var previousError = Console.Error;
		Console.SetOut(TextWriter.Null);
		Console.SetError(TextWriter.Null);
		try
		{
			forget();
			for (var i = 0; i < types.Length; i++)
			{
				forType(types[i]);
			}

			for (var round = 0; round < CreationRounds; round++)
			{
				forget();
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();

				var before = GC.GetAllocatedBytesForCurrentThread();
				var stopwatch = Stopwatch.StartNew();
				for (var i = 0; i < types.Length; i++)
				{
					forType(types[i]);
				}
				stopwatch.Stop();
				var after = GC.GetAllocatedBytesForCurrentThread();
				samples.Add(new CreationSample(stopwatch.Elapsed.TotalMilliseconds, after - before));
			}
		}
		finally
		{
			Console.SetOut(previousOut);
			Console.SetError(previousError);
		}

		var medianMs = Median(samples.Select(x => x.Milliseconds));
		var p95Ms = Percentile(samples.Select(x => x.Milliseconds), 0.95);
		var medianBytes = Median(samples.Select(x => (double)x.Bytes));
		Console.WriteLine();
		Console.WriteLine($"Table creation {name,-10}: {medianMs,8:F2} ms median, {p95Ms,8:F2} ms p95, {medianMs * 1000 / types.Length,7:F2} us/type, {medianBytes / (1024.0 * 1024.0),6:F2} MB, {medianBytes / types.Length,7:F1} B/type");
		return new CreationSummary(medianMs, p95Ms, medianBytes);
	}

	private static void BenchmarkOperation(
		string operation,
		Action<object> generated,
		Action<object> reflection,
		object generatedTarget,
		object reflectionTarget,
		int iterations)
	{
		Warmup(generated, generatedTarget);
		Warmup(reflection, reflectionTarget);

		var generatedSamples = new List<Sample>(DispatchRounds);
		var reflectionSamples = new List<Sample>(DispatchRounds);
		for (var round = 0; round < DispatchRounds; round++)
		{
			if ((round & 1) == 0)
			{
				generatedSamples.Add(Measure(generated, generatedTarget, iterations));
				reflectionSamples.Add(Measure(reflection, reflectionTarget, iterations));
			}
			else
			{
				reflectionSamples.Add(Measure(reflection, reflectionTarget, iterations));
				generatedSamples.Add(Measure(generated, generatedTarget, iterations));
			}
		}

		var generatedMedian = MedianSample(generatedSamples);
		var reflectionMedian = MedianSample(reflectionSamples);
		Console.WriteLine();
		Console.WriteLine($"{operation} ({iterations:N0} calls, median of {DispatchRounds})");
		PrintSample("Generated", generatedMedian);
		PrintSample("Reflection", reflectionMedian);
		Console.WriteLine($"  Speedup   : {reflectionMedian.NanosecondsPerCall / generatedMedian.NanosecondsPerCall,8:F2}x, {reflectionMedian.BytesPerCall - generatedMedian.BytesPerCall,8:F2} B/call saved");
	}

	private static void PrintSample(string name, Sample sample)
	{
		var millionCallsPerSecond = sample.NanosecondsPerCall <= 0 ? 0 : 1000.0 / sample.NanosecondsPerCall;
		Console.WriteLine($"  {name,-10}: {sample.NanosecondsPerCall,8:F2} ns/call, {sample.BytesPerCall,8:F2} B/call, {millionCallsPerSecond,8:F1} M calls/s");
	}

	private static void Warmup(Action<object> action, object argument)
	{
		for (var i = 0; i < WarmupIterations; i++)
		{
			action(argument);
		}
	}

	private static Sample Measure(Action<object> action, object argument, int iterations)
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();
		var before = GC.GetAllocatedBytesForCurrentThread();
		var stopwatch = Stopwatch.StartNew();
		for (var i = 0; i < iterations; i++)
		{
			action(argument);
		}
		stopwatch.Stop();
		var after = GC.GetAllocatedBytesForCurrentThread();
		return new Sample(stopwatch.Elapsed.TotalNanoseconds / iterations, (after - before) / (double)iterations);
	}

	private static Sample MedianSample(List<Sample> samples)
	{
		return new Sample(
			Median(samples.Select(x => x.NanosecondsPerCall)),
			Median(samples.Select(x => x.BytesPerCall)));
	}

	private static double Median(IEnumerable<double> values)
	{
		var sorted = values.OrderBy(x => x).ToArray();
		if (sorted.Length == 0)
		{
			return 0;
		}
		return (sorted.Length & 1) == 1
			? sorted[sorted.Length / 2]
			: (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
	}

	private static double Percentile(IEnumerable<double> values, double percentile)
	{
		var sorted = values.OrderBy(x => x).ToArray();
		if (sorted.Length == 0)
		{
			return 0;
		}
		var index = (int)Math.Ceiling(percentile * sorted.Length) - 1;
		return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
	}

	private static Type[] GetTypes(Assembly assembly)
	{
		return assembly.GetTypes()
			.Where(x => x.Namespace == "Benchmarks" && x.Name.StartsWith("BenchComponent", StringComparison.Ordinal))
			.OrderBy(x => x.Name, StringComparer.Ordinal)
			.ToArray();
	}

	private static object ResolveTable(Type type, Func<Type, object> forType)
	{
		return forType(type);
	}

	private static object CreateTarget(object table)
	{
		var type = (Type)table.GetType().GetProperty("Type")!.GetValue(table)!;
		try
		{
			return Activator.CreateInstance(type)!;
		}
		catch (MissingMethodException)
		{
			return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
		}
	}

	private static Action<object> CreateAction(object table, MethodInfo method)
	{
		var parameter = Expression.Parameter(typeof(object), "target");
		var call = Expression.Call(Expression.Constant(table, table.GetType()), method, Expression.Convert(parameter, method.GetParameters()[0].ParameterType));
		return Expression.Lambda<Action<object>>(call, parameter).Compile();
	}

	private static Action<object> CreateTableDelegate(object table, Type scriptType, string methodName)
	{
		var method = scriptType.GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
		return CreateAction(table, method);
	}

	private static Action<object> CreateInvokeDelegate(object table, Type scriptType, object message)
	{
		var method = scriptType.GetMethod("Invoke", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
		var parameter = Expression.Parameter(typeof(object), "target");
		var call = Expression.Call(
			Expression.Constant(table, table.GetType()),
			method,
			Expression.Convert(parameter, method.GetParameters()[0].ParameterType),
			Expression.Constant(message, method.GetParameters()[1].ParameterType));
		return Expression.Lambda<Action<object>>(call, parameter).Compile();
	}

	private static Func<object, string, object?, bool> CreateSendMessageDelegate(object table, Type scriptType)
	{
		var method = scriptType.GetMethod("SendMessage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
		var target = Expression.Parameter(typeof(object), "target");
		var name = Expression.Parameter(typeof(string), "name");
		var value = Expression.Parameter(typeof(object), "value");
		var call = Expression.Call(
			Expression.Constant(table, table.GetType()),
			method,
			Expression.Convert(target, method.GetParameters()[0].ParameterType),
			name,
			value);
		return Expression.Lambda<Func<object, string, object?, bool>>(call, target, name, value).Compile();
	}

	private static Action CreateAction(MethodInfo method)
	{
		return (Action)Delegate.CreateDelegate(typeof(Action), method);
	}

	private static Func<Type, object> CreateFor(MethodInfo method)
	{
		var parameter = Expression.Parameter(typeof(Type), "type");
		var call = Expression.Convert(Expression.Call(method, parameter), typeof(object));
		return Expression.Lambda<Func<Type, object>>(call, parameter).Compile();
	}

	private static CompiledBenchmark Compile(string source, string assemblyName, string refsDirectory, string enginePath, bool generated)
	{
		var stopwatch = Stopwatch.StartNew();
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var references = new List<MetadataReference>();
		var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
		if (!string.IsNullOrEmpty(tpa))
		{
			foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
			{
				references.Add(MetadataReference.CreateFromFile(path));
			}
		}
		references.Add(MetadataReference.CreateFromFile(enginePath));

		var compilation = CSharpCompilation.Create(
			assemblyName,
			new[] { CSharpSyntaxTree.ParseText(source, parseOptions, assemblyName + ".cs") },
			references,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				optimizationLevel: OptimizationLevel.Release,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));

		var inputErrors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		if (inputErrors.Count > 0)
		{
			throw new InvalidOperationException(string.Join(Environment.NewLine, inputErrors));
		}

		var generatedFiles = 0;
		long generatedSourceBytes = 0;
		if (generated)
		{
			var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
			driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
			var errors = diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
			if (errors.Count > 0)
			{
				throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
			}
			var generatedTrees = outputCompilation.SyntaxTrees
				.Where(tree => !compilation.SyntaxTrees.Contains(tree))
				.ToArray();
			generatedFiles = generatedTrees.Length;
			generatedSourceBytes = generatedTrees.Sum(tree => Encoding.UTF8.GetByteCount(tree.GetText().ToString()));
			compilation = (CSharpCompilation)outputCompilation;
		}

		var emitErrors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		if (emitErrors.Count > 0)
		{
			throw new InvalidOperationException(string.Join(Environment.NewLine, emitErrors));
		}

		using var stream = new MemoryStream();
		var emit = compilation.Emit(stream);
		if (!emit.Success)
		{
			throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
		}

		var assemblyBytes = stream.Length;
		var assembly = Assembly.Load(stream.ToArray());
		stopwatch.Stop();
		return new CompiledBenchmark(assembly, generatedFiles, generatedSourceBytes, assemblyBytes, stopwatch.Elapsed.TotalMilliseconds);
	}

	private static string BuildSource()
	{
		var source = new StringBuilder();
		source.AppendLine("using System;");
		source.AppendLine("using System.Collections.Generic;");
		source.AppendLine("using Ferrite;");
		source.AppendLine("using Ferrite.Lifecycle;");
		source.AppendLine();
		source.AppendLine("namespace Benchmarks");
		source.AppendLine("{");
		for (var i = 0; i < TypeCount; i++)
		{
			source.Append("\tpublic class BenchComponent").Append(i).AppendLine(" : MonoBehaviour");
			source.AppendLine("\t{");
			source.AppendLine("\t\tpublic void Awake() { }");
			source.AppendLine("\t\tpublic void Update() { }");
			source.AppendLine("\t\tpublic void OnDestroy() { }");
			source.AppendLine("\t}");
		}

		source.AppendLine("\tpublic class BenchComponent : MonoBehaviour");
		source.AppendLine("\t{");
		source.AppendLine("\t\tpublic void Awake() { }");
		source.AppendLine("\t\tpublic void Start() { }");
		source.AppendLine("\t\tpublic void OnEnable() { }");
		source.AppendLine("\t\tpublic void OnDisable() { }");
		source.AppendLine("\t\tpublic void OnDestroy() { }");
		source.AppendLine("\t\tpublic void FixedUpdate() { }");
		source.AppendLine("\t\tpublic void Update() { }");
		source.AppendLine("\t\tpublic void LateUpdate() { }");
		source.AppendLine("\t\tpublic void Take(int value) { }");
		source.AppendLine("\t\tpublic void Take(string value) { }");
		source.AppendLine("\t\tpublic void Take(object value) { }");
		source.AppendLine("\t\tpublic void Take(params object[] values) { }");
		source.AppendLine("\t}");
		source.AppendLine("}");
		return source.ToString();
	}

	private static string FormatBytes(long bytes)
	{
		if (bytes >= 1024 * 1024)
		{
			return $"{bytes / (1024.0 * 1024.0):F2} MB";
		}
		if (bytes >= 1024)
		{
			return $"{bytes / 1024.0:F1} KB";
		}
		return $"{bytes} B";
	}

	private static string FormatSigned(double bytes)
	{
		return bytes >= 0 ? $"+{FormatBytes((long)Math.Round(bytes))}" : $"-{FormatBytes((long)Math.Round(-bytes))}";
	}

	private readonly record struct Sample(double NanosecondsPerCall, double BytesPerCall);
	private readonly record struct CreationSample(double Milliseconds, long Bytes);
	private readonly record struct CreationSummary(double MedianMs, double P95Ms, double MedianBytes);
	private readonly record struct CompiledBenchmark(Assembly Assembly, int GeneratedFiles, long GeneratedSourceBytes, long AssemblyBytes, double CompileMs);
}
