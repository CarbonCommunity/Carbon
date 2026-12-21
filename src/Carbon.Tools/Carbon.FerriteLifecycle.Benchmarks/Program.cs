using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Carbon.FerriteLifecycle;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
	private static readonly int[] ScalingTypeCounts = { 100, 500, 2_000, 5_000 };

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
		var refsDirectory = Environment.GetEnvironmentVariable("FERRITE_REFS_DIR");
		var verify = false;
		var softPerf = false;
		var scaling = false;
		var realistic = false;
		string? pluginSources = null;
		for (var i = 0; i < args.Length; i++)
		{
			switch (args[i])
			{
				case "--verify":
					verify = true;
					break;
				case "--soft-perf":
					softPerf = true;
					break;
				case "--scaling":
					scaling = true;
					break;
				case "--realistic":
					realistic = true;
					break;
				case "--refs":
					if (++i >= args.Length)
					{
						Console.Error.WriteLine("--refs requires a directory.");
						return 2;
					}
					refsDirectory = args[i];
					break;
				case "--plugin-sources":
					if (++i >= args.Length)
					{
						Console.Error.WriteLine("--plugin-sources requires a directory.");
						return 2;
					}
					pluginSources = args[i];
					break;
				default:
					if (args[i].StartsWith("-", StringComparison.Ordinal))
					{
						Console.Error.WriteLine($"Unknown argument: {args[i]}");
						return 2;
					}
					refsDirectory = args[i];
					break;
			}
		}

		if (string.IsNullOrWhiteSpace(refsDirectory))
		{
			Console.Error.WriteLine("Usage: Carbon.FerriteLifecycle.Benchmarks <Ferrite refs directory> [--verify [--soft-perf]] [--scaling] [--realistic] [--plugin-sources <directory>]");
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
		if (!string.IsNullOrWhiteSpace(pluginSources))
		{
			return RunRealPluginBenchmark(refsDirectory, enginePath, pluginSources, verify);
		}
		if (scaling)
		{
			return RunScalingBenchmark(refsDirectory, enginePath);
		}

		var source = realistic ? BuildRealisticSource() : BuildSource();
		var generated = Compile(source, "Benchmarks.Generated", refsDirectory, enginePath, generated: true);
		var reflection = Compile(source, "Benchmarks.Reflection", refsDirectory, enginePath, generated: false);

		var registry = engine.GetType("Ferrite.Lifecycle.ScriptRegistry", throwOnError: true)!;
		var scriptType = engine.GetType("Ferrite.Lifecycle.ScriptType", throwOnError: true)!;
		var scriptMessage = engine.GetType("Ferrite.Lifecycle.ScriptMessage", throwOnError: true)!;

		var forget = CreateAction(registry.GetMethod("ForgetForReload", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);
		var forType = CreateFor(registry.GetMethod("For", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);

		Console.WriteLine("Ferrite lifecycle benchmark");
		Console.WriteLine($"Refs: {refsDirectory}");
		Console.WriteLine($"Workload: {(realistic ? "realistic methods and a two-level hierarchy" : "empty synthetic methods")}");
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
		var operations = new List<OperationResult>();

		foreach (var updateMethod in new[] { "UpdateOne", "FixedUpdateOne", "LateUpdateOne" })
		{
			var generatedUpdate = CreateTableDelegate(generatedTable, scriptType, updateMethod);
			var reflectionUpdate = CreateTableDelegate(reflectionTable, scriptType, updateMethod);
			operations.Add(BenchmarkOperation(updateMethod, generatedUpdate, reflectionUpdate, generatedTarget, reflectionTarget, UpdateIterations));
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
			operations.Add(BenchmarkOperation($"Invoke({messageName})", generatedInvoke, reflectionInvoke, generatedTarget, reflectionTarget, InvokeIterations));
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
				return 3;
			}

			Action<object> generatedAction = _ => { generatedSend(generatedTarget, sendCase.Name, sendCase.Value); };
			Action<object> reflectionAction = _ => { reflectionSend(reflectionTarget, sendCase.Name, sendCase.Value); };
			operations.Add(BenchmarkOperation($"SendMessage({sendCase.Label})", generatedAction, reflectionAction, generatedTarget, reflectionTarget, SendMessageIterations));
		}

		if (!verify)
		{
			return 0;
		}

		return RunPerfGuard(generated, reflection, generatedCreation, reflectionCreation, operations, softPerf);
	}

	private static int RunRealPluginBenchmark(
		string refsDirectory,
		string enginePath,
		string pluginSources,
		bool verify)
	{
		if (!Directory.Exists(pluginSources))
		{
			Console.Error.WriteLine($"Plugin source directory was not found: {pluginSources}");
			return 2;
		}

		var sources = CollectPluginSources(pluginSources);
		if (sources.Count == 0)
		{
			Console.Error.WriteLine($"No plugin sources were found in: {pluginSources}");
			return 2;
		}

		var extractedSource = BuildRealPluginComponentSource(sources);
		var generated = Compile(extractedSource, "RealPlugins.Generated", refsDirectory, enginePath, generated: true, out var generatorDiagnostics);
		var reflection = Compile(extractedSource, "RealPlugins.Reflection", refsDirectory, enginePath, generated: false, out _);

		var engine = AssemblyLoadContext.Default.LoadFromAssemblyPath(enginePath);
		var registry = engine.GetType("Ferrite.Lifecycle.ScriptRegistry", throwOnError: true)!;
		var scriptType = engine.GetType("Ferrite.Lifecycle.ScriptType", throwOnError: true)!;
		var monoBehaviour = engine.GetType("Ferrite.MonoBehaviour", throwOnError: true)!;
		var forget = CreateAction(registry.GetMethod("ForgetForReload", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);
		var forType = CreateFor(registry.GetMethod("For", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);

		var generatedTypes = GetComponentTypes(generated.Assembly, monoBehaviour);
		var reflectionTypes = GetComponentTypes(reflection.Assembly, monoBehaviour);

		Console.WriteLine("Ferrite lifecycle real-plugin component benchmark");
		Console.WriteLine($"Refs: {refsDirectory}");
		Console.WriteLine($"Plugin sources: {pluginSources} ({sources.Count} files, extracted {generatedTypes.Length} components)");
		Console.WriteLine($"Runtime: {Environment.Version}, processors: {Environment.ProcessorCount}");
		Console.WriteLine();
		PrintCompilation("Generated", generated);
		PrintCompilation("Reflection", reflection);
		Console.WriteLine($"Compile overhead: +{generated.CompileMs - reflection.CompileMs:F1} ms");
		Console.WriteLine(
			$"Fallback warnings: FER3002={generatorDiagnostics.Count(x => x.Id == "FER3002")}, " +
			$"FER3003={generatorDiagnostics.Count(x => x.Id == "FER3003")}, " +
			$"FER3001={generatorDiagnostics.Count(x => x.Id == "FER3001")}");
		Console.WriteLine();
		if (verify)
		{
			var failures = new List<string>();
			if (generatedTypes.Length == 0)
			{
				failures.Add("The extracted corpus produced no component tables.");
			}
			if (generatorDiagnostics.Any(x => x.Id == "FER3001"))
			{
				failures.Add("The extracted corpus produced FER3001 generation failures.");
			}
			if (generated.GeneratedFiles == 0)
			{
				failures.Add("The extracted corpus produced no generated files.");
			}
			if (failures.Count > 0)
			{
				Console.WriteLine("PLUGIN CORPUS GUARD: FAIL");
				foreach (var failure in failures)
				{
					Console.WriteLine("  - " + failure);
				}
				return 1;
			}
			Console.WriteLine("PLUGIN CORPUS GUARD: PASS");
			Console.WriteLine();
		}

		var generatedCreation = BenchmarkCreation("Generated", generatedTypes, forget, forType);
		var reflectionCreation = BenchmarkCreation("Reflection", reflectionTypes, forget, forType);
		Console.WriteLine($"Creation speedup: {reflectionCreation.MedianMs / generatedCreation.MedianMs:F2}x");
		Console.WriteLine($"Allocation delta (generated - reflection): {FormatSigned(generatedCreation.MedianBytes - reflectionCreation.MedianBytes)}");

		foreach (var updateMethod in new[] { "UpdateOne", "FixedUpdateOne", "LateUpdateOne" })
		{
			var methodName = updateMethod.Substring(0, updateMethod.Length - "One".Length);
			var generatedComponent = generatedTypes.FirstOrDefault(type => HasNoArgumentMethod(type, methodName));
			var reflectionComponent = reflectionTypes.FirstOrDefault(type => HasNoArgumentMethod(type, methodName));
			if (generatedComponent == null || reflectionComponent == null)
			{
				Console.WriteLine();
				Console.WriteLine($"{updateMethod} skipped: no real plugin component exposes {methodName}().");
				continue;
			}

			var generatedTable = ResolveTable(generatedComponent, forType);
			var reflectionTable = ResolveTable(reflectionComponent, forType);
			var generatedTarget = CreateTarget(generatedTable);
			var reflectionTarget = CreateTarget(reflectionTable);
			var generatedUpdate = CreateTableDelegate(generatedTable, scriptType, updateMethod);
			var reflectionUpdate = CreateTableDelegate(reflectionTable, scriptType, updateMethod);
			BenchmarkOperation($"{updateMethod} ({generatedComponent.FullName})", generatedUpdate, reflectionUpdate, generatedTarget, reflectionTarget, UpdateIterations);
		}

		return 0;
	}

	private static List<(string Name, string Source)> CollectPluginSources(string directory)
	{
		var sources = new List<(string Name, string Source)>();
		foreach (var path in Directory.EnumerateFiles(directory, "*.cs", SearchOption.TopDirectoryOnly))
		{
			sources.Add((Path.GetFileName(path), File.ReadAllText(path)));
		}

		foreach (var path in Directory.EnumerateFiles(directory, "*.cszip", SearchOption.TopDirectoryOnly))
		{
			using var archive = ZipFile.OpenRead(path);
			foreach (var entry in archive.Entries.Where(entry => entry.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
			{
				using var reader = new StreamReader(entry.Open());
				sources.Add((Path.GetFileName(path) + "/" + entry.FullName, reader.ReadToEnd()));
			}
		}

		return sources;
	}

	private sealed class ExtractedPluginGroup
	{
		public string Key = string.Empty;
		public List<ClassDeclarationSyntax> Chain = new();
		public List<ClassDeclarationSyntax> Components = new();
	}

	private static string BuildRealPluginComponentSource(List<(string Name, string Source)> files)
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: new[] { "FERRITE" });
		var groups = new Dictionary<string, ExtractedPluginGroup>(StringComparer.Ordinal);
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var file in files)
		{
			var root = CSharpSyntaxTree.ParseText(file.Source, parseOptions, file.Name).GetCompilationUnitRoot();
			var privateTypes = root.DescendantNodes()
				.OfType<ClassDeclarationSyntax>()
				.Where(type => type.Modifiers.Any(SyntaxKind.PrivateKeyword))
				.Select(type => type.Identifier.ValueText)
				.ToHashSet(StringComparer.Ordinal);
			foreach (var component in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
			{
				if (GetComponentBaseName(component) == null
				    || component.TypeParameterList != null
				    || component.Modifiers.Any(SyntaxKind.StaticKeyword)
				    || component.Modifiers.Any(SyntaxKind.AbstractKeyword))
				{
					continue;
				}

				var chain = new List<ClassDeclarationSyntax>();
				for (var node = component.Parent; node != null; node = node.Parent)
				{
					if (node is ClassDeclarationSyntax outer)
					{
						chain.Add(outer);
					}
				}

				chain.Reverse();
				if (chain.Any(type => type.TypeParameterList != null))
				{
					continue;
				}

				var namespaceName = GetNamespaceName(component);
				var key = namespaceName + "|" + string.Join("/", chain.Select(type => type.Identifier.ValueText));
				if (!seen.Add(key + "/" + component.Identifier.ValueText))
				{
					continue;
				}

				if (!groups.TryGetValue(key, out var group))
				{
					group = new ExtractedPluginGroup { Key = key, Chain = chain };
					groups[key] = group;
				}

				group.Components.Add(component);
			}
		}

		var source = new StringBuilder();
		source.AppendLine("using System;");
		source.AppendLine("using System.Collections;");
		source.AppendLine("using Ferrite;");
		source.AppendLine();
		source.AppendLine("namespace Benchmarks.RealPluginCorpus");
		source.AppendLine("{");
		source.AppendLine("\tpublic class FacepunchBehaviour : MonoBehaviour { }");
		source.AppendLine("\tpublic class LootHandler : MonoBehaviour { }");
		var groupIndex = 0;
		foreach (var group in groups.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value))
		{
			source.Append("\tnamespace G").Append(groupIndex++).AppendLine();
			source.AppendLine("\t{");
			var indent = "\t\t";
			for (var i = 0; i < group.Chain.Count; i++)
			{
				source.Append(indent).Append(ModifierFor(group.Chain[i], i > 0)).Append("class ")
					.Append(group.Chain[i].Identifier.ValueText).AppendLine();
				source.Append(indent).AppendLine("{");
				indent += "\t";
			}

			foreach (var component in group.Components)
			{
				AppendExtractedComponent(source, component, indent);
			}

			for (var i = 0; i < group.Chain.Count; i++)
			{
				indent = indent.Substring(1);
				source.Append(indent).AppendLine("}");
			}

			source.AppendLine("\t}");
		}

		source.AppendLine("}");
		return source.ToString();
	}

	private static void AppendExtractedComponent(StringBuilder source, ClassDeclarationSyntax component, string indent)
	{
		var baseName = GetComponentBaseName(component)!;
		var baseType = baseName switch
		{
			"MonoBehaviour" => "global::Ferrite.MonoBehaviour",
			"FacepunchBehaviour" => "global::Benchmarks.RealPluginCorpus.FacepunchBehaviour",
			"LootHandler" => "global::Benchmarks.RealPluginCorpus.LootHandler",
			_ => "global::Ferrite.MonoBehaviour"
		};
		var componentNested = component.Parent is ClassDeclarationSyntax;
		var privateTypes = component.SyntaxTree.GetRoot().DescendantNodes()
			.OfType<ClassDeclarationSyntax>()
			.Where(type => type.Modifiers.Any(SyntaxKind.PrivateKeyword))
			.Select(type => type.Identifier.ValueText)
			.ToHashSet(StringComparer.Ordinal);
		var nestedParameters = new HashSet<string>(StringComparer.Ordinal);
		var methods = new List<string>();
		var signatures = new HashSet<string>(StringComparer.Ordinal);
		foreach (var method in component.Members.OfType<MethodDeclarationSyntax>())
		{
			if (method.Modifiers.Any(SyntaxKind.StaticKeyword)
			    || method.Modifiers.Any(SyntaxKind.AbstractKeyword)
			    || method.TypeParameterList != null
			    || method.ParameterList.Parameters.Count > 1
			    || method.ReturnType is RefTypeSyntax
			    || method.Identifier.ValueText.StartsWith("<", StringComparison.Ordinal))
			{
				continue;
			}

			var name = method.Identifier.ValueText;
			var returnType = RightmostName(method.ReturnType) == "IEnumerator"
				? "System.Collections.IEnumerator"
				: "void";
			var parameterText = string.Empty;
			if (method.ParameterList.Parameters.Count == 1)
			{
				var parameter = method.ParameterList.Parameters[0];
				var prefix = string.Empty;
				if (parameter.Modifiers.Any(SyntaxKind.RefKeyword))
				{
					prefix = "ref ";
				}
				else if (parameter.Modifiers.Any(SyntaxKind.OutKeyword))
				{
					prefix = "out ";
				}
				else if (parameter.Modifiers.Any(SyntaxKind.InKeyword))
				{
					prefix = "in ";
				}
				else if (parameter.Modifiers.Any(SyntaxKind.ParamsKeyword))
				{
					prefix = "params ";
				}

				parameterText = prefix + MapParameterType(parameter.Type, privateTypes, nestedParameters) + " value";
			}

			var signature = name + "(" + parameterText + ")";
			if (!signatures.Add(signature))
			{
				continue;
			}

			var body = returnType == "void" ? "{ }" : "{ yield break; }";
			methods.Add(ModifierFor(method, nested: true) + returnType + " " + name + "(" + parameterText + ") " + body);
		}

		source.Append(indent).Append(ModifierFor(component, componentNested)).Append("class ")
			.Append(component.Identifier.ValueText).Append(" : ").Append(baseType).AppendLine();
		source.Append(indent).AppendLine("{");
		foreach (var nested in nestedParameters.OrderBy(name => name, StringComparer.Ordinal))
		{
			source.Append(indent).Append("\tprivate class ").Append(nested).AppendLine(" { }");
		}

		foreach (var method in methods)
		{
			source.Append(indent).Append('\t').AppendLine(method);
		}

		source.Append(indent).AppendLine("}");
	}

	private static string MapParameterType(TypeSyntax? type, HashSet<string> privateTypes, HashSet<string> nestedParameters)
	{
		if (type is NullableTypeSyntax nullable)
		{
			var inner = MapParameterType(nullable.ElementType, privateTypes, nestedParameters);
			return inner is "int" or "long" or "short" or "byte" or "sbyte" or "uint" or "ulong" or "ushort" or "char" or "float" or "double" or "bool"
				? inner + "?"
				: "object";
		}

		if (type is ArrayTypeSyntax array)
		{
			return MapParameterType(array.ElementType, privateTypes, nestedParameters) + "[]";
		}

		var name = RightmostName(type);
		switch (name)
		{
			case "bool":
			case "byte":
			case "sbyte":
			case "short":
			case "ushort":
			case "int":
			case "uint":
			case "long":
			case "ulong":
			case "char":
			case "float":
			case "double":
			case "string":
			case "object":
				return name;
			case "Collision":
				return "global::Ferrite.Collision";
			case "IEnumerator":
				return "System.Collections.IEnumerator";
		}

		if (!string.IsNullOrEmpty(name) && privateTypes.Contains(name))
		{
			nestedParameters.Add(name);
			return name;
		}

		return "object";
	}

	private static string? GetComponentBaseName(ClassDeclarationSyntax component)
	{
		var baseType = component.BaseList?.Types.FirstOrDefault()?.Type;
		var name = RightmostName(baseType);
		return name is "MonoBehaviour" or "FacepunchBehaviour" or "LootHandler" ? name : null;
	}

	private static string RightmostName(SyntaxNode? node)
	{
		return node switch
		{
			PredefinedTypeSyntax predefined => predefined.Keyword.ValueText,
			NullableTypeSyntax nullable => RightmostName(nullable.ElementType),
			ArrayTypeSyntax array => RightmostName(array.ElementType),
			IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
			GenericNameSyntax generic => generic.Identifier.ValueText,
			QualifiedNameSyntax qualified => RightmostName(qualified.Right),
			AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
			_ => node?.ToString() ?? string.Empty
		};
	}

	private static string GetNamespaceName(SyntaxNode node)
	{
		return string.Join(".", node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(x => x.Name.ToString()));
	}

	private static string ModifierFor(MemberDeclarationSyntax member, bool nested)
	{
		if (member.Modifiers.Any(SyntaxKind.PrivateKeyword) && member.Modifiers.Any(SyntaxKind.ProtectedKeyword))
		{
			return "private protected ";
		}
		if (member.Modifiers.Any(SyntaxKind.ProtectedKeyword) && member.Modifiers.Any(SyntaxKind.InternalKeyword))
		{
			return "protected internal ";
		}
		if (member.Modifiers.Any(SyntaxKind.PrivateKeyword))
		{
			return "private ";
		}
		if (member.Modifiers.Any(SyntaxKind.ProtectedKeyword))
		{
			return "protected ";
		}
		if (member.Modifiers.Any(SyntaxKind.InternalKeyword))
		{
			return "internal ";
		}
		if (member.Modifiers.Any(SyntaxKind.PublicKeyword))
		{
			return "public ";
		}

		return nested ? "private " : "internal ";
	}

	private static Type[] GetComponentTypes(Assembly assembly, Type monoBehaviour)
	{
		try
		{
			return assembly.GetTypes()
				.Where(type => !type.IsAbstract && monoBehaviour.IsAssignableFrom(type))
				.OrderBy(type => type.FullName, StringComparer.Ordinal)
				.ToArray();
		}
		catch (ReflectionTypeLoadException exception)
		{
			return exception.Types
				.Where(type => type != null && !type.IsAbstract && monoBehaviour.IsAssignableFrom(type))
				.Select(type => type!)
				.OrderBy(type => type.FullName, StringComparer.Ordinal)
				.ToArray();
		}
	}

	private static bool HasNoArgumentMethod(Type type, string name)
	{
		for (var current = type; current != null && current != typeof(object); current = current.BaseType)
		{
			var method = current.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
			if (method != null && method.ReturnType == typeof(void))
			{
				return true;
			}
		}

		return false;
	}

	private static int RunPerfGuard(
		CompiledBenchmark generated,
		CompiledBenchmark reflection,
		CreationSummary generatedCreation,
		CreationSummary reflectionCreation,
		List<OperationResult> operations,
		bool softPerf)
	{
		var hardFailures = new List<string>();
		var softFailures = new List<string>();
		void CheckHard(bool condition, string message)
		{
			if (!condition)
			{
				hardFailures.Add(message);
			}
		}

		void CheckSoft(bool condition, string message)
		{
			if (!condition)
			{
				softFailures.Add(message);
			}
		}

		CheckHard(generated.GeneratedFiles >= TypeCount + 1, $"Expected at least {TypeCount + 1} generated files, got {generated.GeneratedFiles}.");
		CheckHard(generated.GeneratedSourceBytes <= 2_500_000, $"Generated source is too large: {generated.GeneratedSourceBytes} bytes.");
		CheckHard(generated.AssemblyBytes <= 800_000, $"Generated assembly is too large: {generated.AssemblyBytes} bytes.");
		CheckSoft(generated.CompileMs <= reflection.CompileMs + 30_000, $"Generated compile overhead is too high: {generated.CompileMs - reflection.CompileMs:F1} ms.");
		CheckSoft(generatedCreation.MedianMs > 0 && reflectionCreation.MedianMs / generatedCreation.MedianMs >= 10, "Cold table creation speedup is below 10x.");
		CheckHard(generatedCreation.MedianBytes / (TypeCount + 1) <= 512, $"Generated table creation allocates too much: {generatedCreation.MedianBytes / (TypeCount + 1):F1} B/type.");

		foreach (var operation in operations)
		{
			var speedup = operation.Generated.NanosecondsPerCall <= 0
				? 0
				: operation.Reflection.NanosecondsPerCall / operation.Generated.NanosecondsPerCall;
			var minimumSpeedup = operation.Name.Contains("(miss)", StringComparison.Ordinal)
				? 0.5
				: operation.Name.StartsWith("Invoke(", StringComparison.Ordinal) ? 1.2 : 1.5;
			CheckSoft(speedup >= minimumSpeedup, $"{operation.Name} speedup is below {minimumSpeedup:F1}x: {speedup:F2}x.");
			if (operation.Name.StartsWith("SendMessage(", StringComparison.Ordinal))
			{
				CheckHard(operation.Generated.BytesPerCall <= 0.01, $"{operation.Name} allocates {operation.Generated.BytesPerCall:F2} B/call.");
			}
		}

		Console.WriteLine();
		if (hardFailures.Count == 0)
		{
			Console.WriteLine(softPerf ? "PERF GUARD: PASS (hard gates; performance report only)" : "PERF GUARD: PASS");
		}
		else
		{
			Console.WriteLine("HARD GATES: FAIL");
			foreach (var failure in hardFailures)
			{
				Console.WriteLine("  - " + failure);
			}
		}

		if (softFailures.Count > 0)
		{
			Console.WriteLine(softPerf ? "PERF REPORT: soft regression(s) (not a gate in --soft-perf mode)" : "PERF GUARD: FAIL (performance)");
			foreach (var failure in softFailures)
			{
				Console.WriteLine("  - " + failure);
			}
		}
		else if (hardFailures.Count == 0)
		{
			Console.WriteLine("PERF REPORT: no soft regressions");
		}

		if (hardFailures.Count > 0)
		{
			return 1;
		}
		return !softPerf && softFailures.Count > 0 ? 1 : 0;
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

	private static OperationResult BenchmarkOperation(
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
		return new OperationResult(operation, generatedMedian, reflectionMedian);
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

	private static List<MetadataReference> CreateBenchmarkReferences(string enginePath)
	{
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
		return references;
	}

	private static CompiledBenchmark Compile(string source, string assemblyName, string refsDirectory, string enginePath, bool generated)
	{
		return Compile(source, assemblyName, refsDirectory, enginePath, generated, out _);
	}

	private static CompiledBenchmark Compile(string source, string assemblyName, string refsDirectory, string enginePath, bool generated, out Diagnostic[] generatorDiagnostics)
	{
		generatorDiagnostics = Array.Empty<Diagnostic>();
		var stopwatch = Stopwatch.StartNew();
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var references = CreateBenchmarkReferences(enginePath);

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
			generatorDiagnostics = diagnostics.ToArray();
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

	private static int RunScalingBenchmark(string refsDirectory, string enginePath)
	{
		Console.WriteLine("Ferrite lifecycle scaling benchmark");
		Console.WriteLine($"Refs: {refsDirectory}");
		Console.WriteLine($"Runtime: {Environment.Version}, processors: {Environment.ProcessorCount}");
		Console.WriteLine();

		foreach (var count in ScalingTypeCounts)
		{
			var source = BuildScalingSource(count);
			var generated = Compile(source, "Scaling.Generated." + count, refsDirectory, enginePath, generated: true);
			var reflection = Compile(source, "Scaling.Reflection." + count, refsDirectory, enginePath, generated: false);
			var incremental = MeasureIncrementalEdit(source, count, refsDirectory, enginePath);
			Console.WriteLine(
				$"{count,5} types: generated {generated.CompileMs,8:F1} ms, reflection {reflection.CompileMs,7:F1} ms, " +
				$"overhead +{generated.CompileMs - reflection.CompileMs,7:F1} ms, " +
				$"files {generated.GeneratedFiles,5}, source {FormatBytes(generated.GeneratedSourceBytes),9}, " +
				$"assembly {FormatBytes(generated.AssemblyBytes),9}, incremental edit {incremental,7:F1} ms");
		}

		return 0;
	}

	private static double MeasureIncrementalEdit(string source, int count, string refsDirectory, string enginePath)
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var references = CreateBenchmarkReferences(enginePath);
		var sourceTree = CSharpSyntaxTree.ParseText(source, parseOptions, "Scaling.cs");
		var compilation = CSharpCompilation.Create(
			"Scaling.Incremental." + count,
			new[] { sourceTree },
			references,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				optimizationLevel: OptimizationLevel.Release,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));
		GeneratorDriver driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var initialDiagnostics);
		if (initialDiagnostics.Any(x => x.Severity == DiagnosticSeverity.Error))
		{
			throw new InvalidOperationException(string.Join(Environment.NewLine, initialDiagnostics));
		}

		var marker = "public void Awake() { }";
		var index = source.IndexOf(marker, StringComparison.Ordinal);
		if (index < 0)
		{
			throw new InvalidOperationException("Scaling source has no Awake method to edit.");
		}
		var changedSource = source.Substring(0, index) + marker + " public void OnEnable() { }" + source.Substring(index + marker.Length);
		var changedTree = CSharpSyntaxTree.ParseText(changedSource, parseOptions, "Scaling.cs");
		var changedCompilation = compilation.ReplaceSyntaxTree(sourceTree, changedTree);
		var stopwatch = Stopwatch.StartNew();
		driver = driver.RunGenerators(changedCompilation);
		stopwatch.Stop();
		var result = driver.GetRunResult().Results.Single();
		if (result.Diagnostics.Any(x => x.Severity == DiagnosticSeverity.Error))
		{
			throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
		}
		if (result.GeneratedSources.Length < count + 1)
		{
			throw new InvalidOperationException($"Expected at least {count + 1} generated sources, got {result.GeneratedSources.Length}.");
		}
		return stopwatch.Elapsed.TotalMilliseconds;
	}

	private static string BuildScalingSource(int count)
	{
		var source = new StringBuilder();
		source.AppendLine("using System;");
		source.AppendLine("using System.Collections.Generic;");
		source.AppendLine("using Ferrite;");
		source.AppendLine("using Ferrite.Lifecycle;");
		source.AppendLine("namespace Benchmarks");
		source.AppendLine("{");
		for (var i = 0; i < count; i++)
		{
			source.Append("\tpublic class ScalingComponent").Append(i).AppendLine(" : MonoBehaviour");
			source.AppendLine("\t{");
			source.AppendLine("\t\tpublic void Awake() { }");
			source.AppendLine("\t\tpublic void Update() { }");
			source.AppendLine("\t}");
		}
		source.AppendLine("}");
		return source.ToString();
	}

	private static string BuildRealisticSource()
	{
		var source = new StringBuilder();
		source.AppendLine("using System;");
		source.AppendLine("using System.Collections.Generic;");
		source.AppendLine("using Ferrite;");
		source.AppendLine("using Ferrite.Lifecycle;");
		source.AppendLine("namespace Benchmarks");
		source.AppendLine("{");
		source.AppendLine("\tpublic class BenchBase : MonoBehaviour");
		source.AppendLine("\t{");
		source.AppendLine("\t\tprotected int Counter;");
		source.AppendLine("\t\tpublic void Awake() { Counter = 1; }");
		source.AppendLine("\t\tpublic virtual void Update() { Counter += 3; if (Counter > 1_000_000) Counter = 0; }");
		source.AppendLine("\t\tpublic void OnDestroy() { Counter = 0; }");
		source.AppendLine("\t}");
		for (var i = 0; i < TypeCount; i++)
		{
			source.Append("\tpublic class BenchComponent").Append(i).AppendLine(" : BenchBase");
			source.AppendLine("\t{");
			source.AppendLine("\t\tpublic override void Update() { Counter += 5; if (Counter > 1_000_000) Counter = 0; }");
			source.AppendLine("\t}");
		}
		source.AppendLine("\tpublic class BenchComponent : BenchBase");
		source.AppendLine("\t{");
		source.AppendLine("\t\tpublic void Start() { Counter += 1; }");
		source.AppendLine("\t\tpublic void OnEnable() { Counter += 2; }");
		source.AppendLine("\t\tpublic void OnDisable() { Counter -= 2; }");
		source.AppendLine("\t\tpublic void FixedUpdate() { Counter += 4; if (Counter > 1_000_000) Counter = 0; }");
		source.AppendLine("\t\tpublic override void Update() { Counter += 7; if (Counter > 1_000_000) Counter = 0; }");
		source.AppendLine("\t\tpublic void LateUpdate() { Counter += 6; if (Counter > 1_000_000) Counter = 0; }");
		source.AppendLine("\t\tpublic void Take(int value) { Counter += value; }");
		source.AppendLine("\t\tpublic void Take(string value) { Counter += value?.Length ?? 0; }");
		source.AppendLine("\t\tpublic void Take(object value) { Counter += (value?.GetHashCode() ?? 0) & 7; }");
		source.AppendLine("\t\tpublic void Take(params object[] values) { Counter += values?.Length ?? 0; }");
		source.AppendLine("\t}");
		source.AppendLine("}");
		return source.ToString();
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
	private readonly record struct OperationResult(string Name, Sample Generated, Sample Reflection);
}
