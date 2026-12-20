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
	private const int CreationRounds = 5;
	private const int DispatchRounds = 5;
	private const int UpdateIterations = 2_000_000;
	private const int InvokeIterations = 1_000_000;
	private const int SendMessageIterations = 1_000_000;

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
		var generatedAssembly = Compile(source, "Benchmarks.Generated", refsDirectory, enginePath, generated: true);
		var reflectionAssembly = Compile(source, "Benchmarks.Reflection", refsDirectory, enginePath, generated: false);

		var registry = engine.GetType("Ferrite.Lifecycle.ScriptRegistry", throwOnError: true)!;
		var scriptType = engine.GetType("Ferrite.Lifecycle.ScriptType", throwOnError: true)!;
		var scriptMessage = engine.GetType("Ferrite.Lifecycle.ScriptMessage", throwOnError: true)!;

		var forget = CreateAction(registry.GetMethod("ForgetForReload", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);
		var forType = CreateFor(registry.GetMethod("For", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);

		Console.WriteLine("Ferrite lifecycle benchmark");
		Console.WriteLine($"Refs: {refsDirectory}");
		Console.WriteLine($"Component types: {TypeCount + 1}");
		Console.WriteLine();

		var generatedTypes = GetTypes(generatedAssembly);
		var reflectionTypes = GetTypes(reflectionAssembly);

		BenchmarkCreation("Generated", generatedTypes, forget, forType);
		BenchmarkCreation("Reflection", reflectionTypes, forget, forType);

		object generatedTable;
		object reflectionTable;
		var previousError = Console.Error;
		Console.SetError(TextWriter.Null);
		try
		{
			generatedTable = ResolveTable(generatedAssembly.GetType("Benchmarks.BenchComponent", throwOnError: true)!, forType);
			reflectionTable = ResolveTable(reflectionAssembly.GetType("Benchmarks.BenchComponent", throwOnError: true)!, forType);
		}
		finally
		{
			Console.SetError(previousError);
		}
		var generatedTarget = CreateTarget(generatedTable);
		var reflectionTarget = CreateTarget(reflectionTable);

		var generatedUpdate = CreateUpdateOneDelegate(generatedTable, scriptType);
		var reflectionUpdate = CreateUpdateOneDelegate(reflectionTable, scriptType);
		BenchmarkDispatch("UpdateOne", generatedUpdate, reflectionUpdate, generatedTarget, reflectionTarget, UpdateIterations);

		var generatedInvoke = CreateInvokeDelegate(generatedTable, scriptType, Enum.Parse(scriptMessage, "Awake"));
		var reflectionInvoke = CreateInvokeDelegate(reflectionTable, scriptType, Enum.Parse(scriptMessage, "Awake"));
		BenchmarkDispatch("Invoke(Awake)", generatedInvoke, reflectionInvoke, generatedTarget, reflectionTarget, InvokeIterations);

		var generatedSendMessage = CreateSendMessageDelegate(generatedTable, scriptType);
		var reflectionSendMessage = CreateSendMessageDelegate(reflectionTable, scriptType);
		BenchmarkSendMessage("SendMessage(Take, 5)", generatedSendMessage, reflectionSendMessage, generatedTarget, reflectionTarget, "Take", 5, SendMessageIterations);

		return 0;
	}

	private static void BenchmarkCreation(string name, Type[] types, Action forget, Func<Type, object> forType)
	{
		var samples = new List<double>(CreationRounds);
		var previousOut = Console.Out;
		var previousError = Console.Error;
		Console.SetOut(TextWriter.Null);
		Console.SetError(TextWriter.Null);
		try
		{
			for (var round = 0; round < CreationRounds; round++)
			{
				forget();
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();

				var stopwatch = Stopwatch.StartNew();
				for (var i = 0; i < types.Length; i++)
				{
					forType(types[i]);
				}
				stopwatch.Stop();
				samples.Add(stopwatch.Elapsed.TotalMilliseconds);
			}
		}
		finally
		{
			Console.SetOut(previousOut);
			Console.SetError(previousError);
		}

		samples.Sort();
		var median = samples[samples.Count / 2];
		Console.WriteLine($"Table creation {name,-10}: {median,8:F2} ms total, {median * 1000 / types.Length,8:F2} us/type (median of {CreationRounds})");
	}

	private static void BenchmarkDispatch(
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
			generatedSamples.Add(Measure(generated, generatedTarget, iterations));
			reflectionSamples.Add(Measure(reflection, reflectionTarget, iterations));
		}
		PrintDispatch(operation, Median(generatedSamples), Median(reflectionSamples), iterations);
	}

	private static void BenchmarkSendMessage(
		string operation,
		Func<object, string, object?, bool> generated,
		Func<object, string, object?, bool> reflection,
		object generatedTarget,
		object reflectionTarget,
		string name,
		object value,
		int iterations)
	{
		Action<object> generatedAction = _ => { generated(generatedTarget, name, value); };
		Action<object> reflectionAction = _ => { reflection(reflectionTarget, name, value); };
		Warmup(generatedAction, generatedTarget);
		Warmup(reflectionAction, reflectionTarget);

		var generatedSamples = new List<Sample>(DispatchRounds);
		var reflectionSamples = new List<Sample>(DispatchRounds);
		for (var round = 0; round < DispatchRounds; round++)
		{
			generatedSamples.Add(Measure(generatedAction, generatedTarget, iterations));
			reflectionSamples.Add(Measure(reflectionAction, reflectionTarget, iterations));
		}
		PrintDispatch(operation, Median(generatedSamples), Median(reflectionSamples), iterations);
	}

	private static void Warmup(Action<object> action, object argument)
	{
		for (var i = 0; i < 100_000; i++)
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

	private static Sample Median(List<Sample> samples)
	{
		samples.Sort((left, right) => left.NanosecondsPerCall.CompareTo(right.NanosecondsPerCall));
		return samples[samples.Count / 2];
	}

	private static void PrintDispatch(string operation, Sample generated, Sample reflection, int iterations)
	{
		Console.WriteLine();
		Console.WriteLine($"{operation} ({iterations} calls)");
		Console.WriteLine($"  Generated : {generated.NanosecondsPerCall,8:F2} ns/call, {generated.BytesPerCall,8:F2} B/call");
		Console.WriteLine($"  Reflection: {reflection.NanosecondsPerCall,8:F2} ns/call, {reflection.BytesPerCall,8:F2} B/call");
		Console.WriteLine($"  Speedup   : {reflection.NanosecondsPerCall / generated.NanosecondsPerCall,8:F2}x");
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

	private static Action<object> CreateUpdateOneDelegate(object table, Type scriptType)
	{
		var method = scriptType.GetMethod("UpdateOne", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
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

	private static Assembly Compile(string source, string assemblyName, string refsDirectory, string enginePath, bool generated)
	{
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

		if (generated)
		{
			var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
			driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
			var errors = diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
			if (errors.Count > 0)
			{
				throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
			}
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

		return Assembly.Load(stream.ToArray());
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

	private readonly record struct Sample(double NanosecondsPerCall, double BytesPerCall);
}
