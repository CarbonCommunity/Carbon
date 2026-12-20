using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed class GeneratorTests
{
	private const string Stubs = """
		using System;
		using System.Collections;
		using System.Collections.Generic;

		namespace Ferrite
		{
			public class Collision { public int Id; }
			public class Collider { public int Id; }
			public class Coroutine { }

			public class MonoBehaviour
			{
				public static int StartCoroutineCalls;
				public static List<object> StartedRoutines = new List<object>();

				public Coroutine StartCoroutine(IEnumerator routine)
				{
					StartCoroutineCalls++;
					StartedRoutines.Add(routine);
					return new Coroutine();
				}
			}
		}

		namespace Ferrite.Lifecycle
		{
			[Flags]
			public enum ScriptMessages : uint
			{
				None = 0,
				Awake = 1,
				OnEnable = 2,
				Start = 4,
				StartRoutine = 8,
				FixedUpdate = 0x10,
				Update = 0x20,
				LateUpdate = 0x40,
				OnDisable = 0x80,
				OnDestroy = 0x100,
				OnApplicationQuit = 0x200,
				OnBeforeTransformParentChanged = 0x400,
				OnTransformParentChanged = 0x800,
				OnTransformChildrenChanged = 0x1000,
				OnCollisionEnter = 0x2000,
				OnCollisionStay = 0x4000,
				OnCollisionExit = 0x8000,
				OnTriggerEnter = 0x10000,
				OnTriggerStay = 0x20000,
				OnTriggerExit = 0x40000,
				OnJointBreak = 0x80000,
				OnApplicationFocus = 0x100000,
				OnBecameVisible = 0x200000,
				OnBecameInvisible = 0x400000,
				OnAnimatorMove = 0x800000
			}

			public enum ScriptMessage
			{
				Awake,
				OnEnable,
				Start,
				OnDisable,
				OnDestroy,
				OnApplicationQuit,
				OnBeforeTransformParentChanged,
				OnTransformParentChanged,
				OnTransformChildrenChanged,
				OnCollisionEnter,
				OnCollisionStay,
				OnCollisionExit,
				OnTriggerEnter,
				OnTriggerStay,
				OnTriggerExit,
				OnJointBreak
			}

			public abstract class ScriptType
			{
				public static List<string> Diagnostics = new List<string>();

				public Type Type { get; }
				public ScriptMessages Messages { get; protected set; }
				public Type OutsideBase { get; }

				protected ScriptType(Type type, ScriptMessages messages, int executionOrder, Type outsideBase)
				{
					Type = type;
					Messages = messages;
					OutsideBase = outsideBase;
				}

				public virtual bool CanCreate => false;
				public virtual MonoBehaviour Create() => throw new InvalidOperationException();
				public virtual void Invoke(MonoBehaviour target, ScriptMessage message) { }
				public virtual void InvokeWith(MonoBehaviour target, ScriptMessage message, object argument) { }
				public virtual void InvokeWith(MonoBehaviour target, ScriptMessage message, float value) { }
				public virtual IEnumerator StartRoutine(MonoBehaviour target) => null;
				public virtual void FixedUpdateOne(MonoBehaviour target) { }
				public virtual void UpdateOne(MonoBehaviour target) { }
				public virtual void LateUpdateOne(MonoBehaviour target) { }
				public virtual bool Send(MonoBehaviour target, string name, object value, ref bool called) => false;
				public virtual bool SendMessage(MonoBehaviour target, string name, object value) => false;
				public bool SendToOutsideBase(MonoBehaviour target, string name, object value, ref bool called) => false;
				public bool SendMessageToOutsideBase(MonoBehaviour target, string name, object value) => false;
				public static void MessageArgumentCount(MonoBehaviour target, string name, int given, int required) => Diagnostics.Add("count:" + name + ":" + given + ":" + required);
				public static void MessageNotFound(MonoBehaviour target, string name) => Diagnostics.Add("notfound:" + name);
				public static void MessageByRef(MonoBehaviour target, string name) => Diagnostics.Add("byref:" + name);
			}

			public abstract class ScriptTableProvider
			{
				public abstract ScriptType Create(Type type);
			}

			[AttributeUsage(AttributeTargets.Assembly)]
			public sealed class ScriptTablesAttribute : Attribute
			{
				public ScriptTablesAttribute(Type provider) { }
			}
		}
		""";

	private static readonly MetadataReference[] References = CreateReferences();

	private static MetadataReference[] CreateReferences()
	{
		var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			typeof(object).Assembly.Location,
			typeof(Enumerable).Assembly.Location,
			typeof(List<>).Assembly.Location,
			typeof(IEnumerator).Assembly.Location,
			typeof(System.Runtime.CompilerServices.UnsafeAccessorAttribute).Assembly.Location,
			typeof(System.CodeDom.Compiler.GeneratedCodeAttribute).Assembly.Location,
			typeof(InvalidOperationException).Assembly.Location,
			typeof(System.Globalization.CultureInfo).Assembly.Location
		};

		return paths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
	}

	private sealed class Generated
	{
		public required Assembly Assembly { get; init; }
		public required string Source { get; init; }
		public required Compilation Compilation { get; init; }

		public Type Type(string name) => Assembly.GetType(name, throwOnError: true)!;

		public ScriptTable? Table(string typeName)
		{
			var providerType = Assembly.GetType("Ferrite.Generated.Lifecycle.ScriptTables", throwOnError: true)!;
			var provider = Activator.CreateInstance(providerType, nonPublic: true)!;
			var create = providerType.GetMethod("Create")!;
			var table = create.Invoke(provider, new object?[] { Type(typeName) });
			return table == null ? null : new ScriptTable(table, Assembly);
		}
	}

	private sealed class ScriptTable
	{
		private readonly object _table;
		private readonly Assembly _assembly;

		public ScriptTable(object table, Assembly assembly)
		{
			_table = table;
			_assembly = assembly;
		}

		public uint Messages => Convert.ToUInt32(_table.GetType().GetProperty("Messages")!.GetValue(_table)!);
		public Type? OutsideBase => (Type?)_table.GetType().GetProperty("OutsideBase")!.GetValue(_table);
		public bool CanCreate => (bool)_table.GetType().GetProperty("CanCreate")!.GetValue(_table)!;

		public uint Flag(string name) => Convert.ToUInt32(Enum.Parse(_assembly.GetType("Ferrite.Lifecycle.ScriptMessages")!, name));

		public object CreateInstance(string fullName)
		{
			return Activator.CreateInstance(_assembly.GetType(fullName, throwOnError: true)!)!;
		}

		public void UpdateOne(string targetTypeName)
		{
			var method = _table.GetType().GetMethods().Single(x => x.Name == "UpdateOne");
			method.Invoke(_table, new[] { CreateInstance(targetTypeName) });
		}

		public void InvokeMessage(string targetTypeName, string messageName)
		{
			var method = _table.GetType().GetMethods().Single(x => x.Name == "Invoke");
			var message = Enum.Parse(_assembly.GetType("Ferrite.Lifecycle.ScriptMessage")!, messageName);
			method.Invoke(_table, new[] { CreateInstance(targetTypeName), message });
		}

		public void InvokeWith(string targetTypeName, string messageName, object? argument)
		{
			var message = Enum.Parse(_assembly.GetType("Ferrite.Lifecycle.ScriptMessage")!, messageName);
			var parameterType = argument is float ? typeof(float) : typeof(object);
			var method = _table.GetType().GetMethods().Single(x => x.Name == "InvokeWith" && x.GetParameters()[2].ParameterType == parameterType);
			method.Invoke(_table, new[] { CreateInstance(targetTypeName), message, argument });
		}

		public bool Send(string targetTypeName, string name, object? value, out bool called)
		{
			var method = _table.GetType().GetMethod("Send")!;
			var args = new object?[] { CreateInstance(targetTypeName), name, value, false };
			var result = (bool)method.Invoke(_table, args)!;
			called = (bool)args[3]!;
			return result;
		}

		public bool SendMessage(string targetTypeName, string name, object? value)
		{
			var method = _table.GetType().GetMethod("SendMessage")!;
			return (bool)method.Invoke(_table, new object?[] { CreateInstance(targetTypeName), name, value })!;
		}
	}

	private static (Generated Generated, string Source, Compilation Compilation) Build(string source, bool compile = true)
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var stubTree = CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs");
		var testTree = CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs");
		var compilation = CSharpCompilation.Create(
			"Tests_" + Guid.NewGuid().ToString("N"),
			new[] { stubTree, testTree },
			References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Disable));

		var inputErrors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(inputErrors.Count == 0, string.Join(Environment.NewLine, inputErrors));

		var driver = CSharpGeneratorDriver.Create(new ISourceGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

		Assert.Empty(generatorDiagnostics.Where(x => x.Severity == DiagnosticSeverity.Error));

		var generatedTree = outputCompilation.SyntaxTrees.SingleOrDefault(x => x.FilePath.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal));
		var generatedSource = generatedTree?.ToString() ?? string.Empty;
		Assert.NotEmpty(generatedSource);

		if (!compile)
		{
			return (null!, generatedSource, outputCompilation);
		}

		using var stream = new MemoryStream();
		var emit = outputCompilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
		var assembly = Assembly.Load(stream.ToArray());
		assembly.GetType("Ferrite.Lifecycle.ScriptType")!.GetField("Diagnostics")!.SetValue(null, new List<string>());
		assembly.GetType("Ferrite.MonoBehaviour")!.GetField("StartCoroutineCalls")!.SetValue(null, 0);
		assembly.GetType("Ferrite.MonoBehaviour")!.GetField("StartedRoutines")!.SetValue(null, new List<object>());
		return (new Generated { Assembly = assembly, Source = generatedSource, Compilation = outputCompilation }, generatedSource, outputCompilation);
	}

	private static List<string> Trace(Generated g)
	{
		return (List<string>)g.Type("Tests.Tracker").GetField("Log")!.GetValue(null)!;
	}

	private static List<string> Diagnostics(Generated g)
	{
		return (List<string>)g.Type("Ferrite.Lifecycle.ScriptType").GetField("Diagnostics")!.GetValue(null)!;
	}

	private static int StartCoroutineCalls(Generated g)
	{
		return (int)g.Type("Ferrite.MonoBehaviour").GetField("StartCoroutineCalls")!.GetValue(null)!;
	}

	private static readonly object Lock = new();

	private static T WithGenerated<T>(string source, Func<Generated, T> action)
	{
		lock (Lock)
		{
			var (generated, _, _) = Build(source);
			return action(generated);
		}
	}

	[Fact]
	public void InvalidOverloadDoesNotHideValidCallbacks()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class MyBehaviour : MonoBehaviour
				{
					public void Update(int ignored) { }
					public void Update() { Tracker.Log.Add("Update"); }
					public void Awake(string ignored) { }
					public void Awake() { Tracker.Log.Add("Awake"); }
					public void OnCollisionEnter(int wrong) { }
					public void OnCollisionEnter(Collision collision) { Tracker.Log.Add("Collision:" + collision.Id); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.MyBehaviour")!;
			Assert.True((table.Messages & table.Flag("Update")) != 0);
			Assert.True((table.Messages & table.Flag("Awake")) != 0);
			Assert.True((table.Messages & table.Flag("OnCollisionEnter")) != 0);

			table.UpdateOne("Tests.MyBehaviour");
			table.InvokeMessage("Tests.MyBehaviour", "Awake");
			var collision = table.CreateInstance("Ferrite.Collision");
			collision.GetType().GetField("Id")!.SetValue(collision, 7);
			table.InvokeWith("Tests.MyBehaviour", "OnCollisionEnter", collision);
			var trace = Trace(generated);
			Assert.Equal(new[] { "Update", "Awake", "Collision:7" }, trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void LifecycleReturnTypesAreValidated()
	{
		var source = """
			using System;
			using System.Collections;
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Bad : MonoBehaviour
				{
					public int Start() => 1;
					public int FixedUpdate() => 1;
					public int Update() => 1;
					public int LateUpdate() => 1;
					public int Awake() => 1;
					public int OnCollisionEnter(Collision collision) => 1;
				}

				public class VoidStart : MonoBehaviour { public void Start() { Tracker.Log.Add("VoidStart"); } }
				public class RoutineStart : MonoBehaviour { public IEnumerator Start() { yield break; } }
				public class GenericRoutineStart : MonoBehaviour { public IEnumerator<int> Start() { yield break; } }
				public class CustomRoutineStart : MonoBehaviour { public CustomEnumerator Start() => new CustomEnumerator(); }
				public class CustomEnumerator : IEnumerator
				{
					public object Current => null;
					public bool MoveNext() => false;
					public void Reset() { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var bad = generated.Table("Tests.Bad")!;
			Assert.Equal(0u, bad.Messages);

			var voidStart = generated.Table("Tests.VoidStart")!;
			Assert.True((voidStart.Messages & voidStart.Flag("Start")) != 0);
			Assert.True((voidStart.Messages & voidStart.Flag("StartRoutine")) == 0);

			foreach (var typeName in new[] { "Tests.RoutineStart", "Tests.GenericRoutineStart", "Tests.CustomRoutineStart" })
			{
				var routine = generated.Table(typeName)!;
				Assert.True((routine.Messages & routine.Flag("Start")) != 0, typeName);
				Assert.True((routine.Messages & routine.Flag("StartRoutine")) != 0, typeName);
			}

			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void BaseClassCallbacksAreFlattenedForNonGenericAndGenericBases()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class BaseBehaviour : MonoBehaviour
				{
					public void Awake() { Tracker.Log.Add("Base.Awake"); }
					public void Update() { Tracker.Log.Add("Base.Update"); }
				}

				public class MidBehaviour : BaseBehaviour { }

				public class GenericBase<T> : MonoBehaviour
				{
					public void OnEnable() { Tracker.Log.Add("Generic.OnEnable"); }
				}

				public class DerivedGeneric : GenericBase<int> { }
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var mid = generated.Table("Tests.MidBehaviour")!;
			Assert.True((mid.Messages & mid.Flag("Update")) != 0);
			Assert.True((mid.Messages & mid.Flag("Awake")) != 0);
			mid.UpdateOne("Tests.MidBehaviour");
			mid.InvokeMessage("Tests.MidBehaviour", "Awake");
			var trace = Trace(generated);
			Assert.Contains("Base.Update", trace);
			Assert.Contains("Base.Awake", trace);

			var derived = generated.Table("Tests.DerivedGeneric")!;
			Assert.True((derived.Messages & derived.Flag("OnEnable")) != 0);
			derived.InvokeMessage("Tests.DerivedGeneric", "OnEnable");
			Assert.Contains("Generic.OnEnable", trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void CollisionCallbacksValidateParameterTypesAndSupportZeroArguments()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Events : MonoBehaviour
				{
					public void OnCollisionEnter(string wrong) { }
					public void OnCollisionStay(Collision collision) { Tracker.Log.Add("Stay:" + collision.Id); }
					public void OnCollisionExit() { Tracker.Log.Add("Exit"); }
					public void OnTriggerEnter(Collider collider) { Tracker.Log.Add("Trigger:" + collider.Id); }
					public void OnTriggerStay(int wrong) { }
					public void OnJointBreak(string wrong) { }
					public void OnJointBreak(float force) { Tracker.Log.Add("Joint:" + force.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Events")!;
			Assert.True((table.Messages & table.Flag("OnCollisionEnter")) == 0);
			Assert.True((table.Messages & table.Flag("OnCollisionStay")) != 0);
			Assert.True((table.Messages & table.Flag("OnCollisionExit")) != 0);
			Assert.True((table.Messages & table.Flag("OnTriggerEnter")) != 0);
			Assert.True((table.Messages & table.Flag("OnTriggerStay")) == 0);
			Assert.True((table.Messages & table.Flag("OnJointBreak")) != 0);

			var collision = table.CreateInstance("Ferrite.Collision");
			collision.GetType().GetField("Id")!.SetValue(collision, 5);
			var collider = table.CreateInstance("Ferrite.Collider");
			collider.GetType().GetField("Id")!.SetValue(collider, 6);
			table.InvokeWith("Tests.Events", "OnCollisionStay", collision);
			table.InvokeWith("Tests.Events", "OnCollisionExit", null);
			table.InvokeWith("Tests.Events", "OnTriggerEnter", collider);
			table.InvokeWith("Tests.Events", "OnJointBreak", 12.5f);
			var trace = Trace(generated);
			Assert.Equal(new[] { "Stay:5", "Exit", "Trigger:6", "Joint:12.5" }, trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void FlagOnlyCallbacksAreRecognized()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Flags : MonoBehaviour
				{
					public void OnAnimatorMove() { Tracker.Log.Add("Animator"); }
					public void OnBecameVisible() { Tracker.Log.Add("Visible"); }
					public void OnBecameInvisible() { Tracker.Log.Add("Invisible"); }
					public void OnApplicationFocus(bool focused) { Tracker.Log.Add("Focus:" + focused); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Flags")!;
			foreach (var flag in new[] { "OnAnimatorMove", "OnBecameVisible", "OnBecameInvisible", "OnApplicationFocus" })
			{
				Assert.True((table.Messages & table.Flag(flag)) != 0, flag);
			}

			Assert.True(table.SendMessage("Tests.Flags", "OnAnimatorMove", null));
			Assert.True(table.SendMessage("Tests.Flags", "OnBecameVisible", null));
			Assert.True(table.SendMessage("Tests.Flags", "OnBecameInvisible", null));
			Assert.True(table.SendMessage("Tests.Flags", "OnApplicationFocus", true));
			var trace = Trace(generated);
			Assert.Equal(new[] { "Animator", "Visible", "Invisible", "Focus:True" }, trace);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void OverloadsAndNumericConversionsAreDispatched()
	{
		var source = """
			using System.Collections.Generic;
			using System.Globalization;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class HitInfo { public int Damage; }
				public class BaseArg { }
				public class DerivedArg : BaseArg { }

				public class Overloads : MonoBehaviour
				{
					public void Hurt(float amount) { Tracker.Log.Add("float:" + amount.ToString(CultureInfo.InvariantCulture)); }
					public void Hurt(HitInfo info) { Tracker.Log.Add("hit:" + info.Damage); }
					public void Choose(BaseArg value) { Tracker.Log.Add("base"); }
					public void Choose(DerivedArg value) { Tracker.Log.Add("derived"); }
					public void Zero() { Tracker.Log.Add("zero"); }
					public void Zero(int value) { Tracker.Log.Add("zero-int:" + value); }
					public void Many(int a, int b) { }
					public void Numeric(int value) { Tracker.Log.Add("int:" + value); }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Overloads")!;
			var hit = (Activator.CreateInstance(generated.Type("Tests.HitInfo"))!);
			hit.GetType().GetField("Damage")!.SetValue(hit, 7);
			var derivedArg = Activator.CreateInstance(generated.Type("Tests.DerivedArg"))!;

			Assert.True(table.Send("Tests.Overloads", "Hurt", 1.5f, out var called));
			Assert.True(called);
			Assert.True(table.Send("Tests.Overloads", "Hurt", hit, out called));
			Assert.True(called);
			Assert.True(table.Send("Tests.Overloads", "Hurt", "wrong", out called));
			Assert.False(called);
			Assert.True(table.Send("Tests.Overloads", "Choose", derivedArg, out called));
			Assert.True(called);
			Assert.True(table.Send("Tests.Overloads", "Zero", 4, out called));
			Assert.True(called);
			Assert.True(table.Send("Tests.Overloads", "Zero", "not-an-int", out called));
			Assert.True(called);

			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", 2));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", 2.75));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", hit));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", "wrong"));
			Assert.True(table.SendMessage("Tests.Overloads", "Many", 1));
			Assert.True(table.SendMessage("Tests.Overloads", "Hurt", null));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", 2.75));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", 3.9f));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", (byte)4));
			Assert.True(table.SendMessage("Tests.Overloads", "Numeric", 5));

			var trace = Trace(generated);
			Assert.Contains("float:1.5", trace);
			Assert.Contains("hit:7", trace);
			Assert.Contains("derived", trace);
			Assert.Contains("zero-int:4", trace);
			Assert.Contains("zero", trace);
			Assert.Contains("float:2", trace);
			Assert.Contains("float:2.75", trace);
			Assert.Contains("int:2", trace);
			Assert.Contains("int:3", trace);
			Assert.Contains("int:4", trace);
			Assert.Contains("int:5", trace);
			var diagnostics = Diagnostics(generated);
			Assert.Contains("notfound:Hurt", diagnostics);
			Assert.Contains("count:Many:1:2", diagnostics);
			Assert.Contains("count:Hurt:0:1", diagnostics);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void PrivateAndGenericTypesAreSkippedWithoutCompileErrors()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class Container
				{
					private class Hidden : MonoBehaviour
					{
						public void Update() { }
					}
				}

				public class Generic<T> : MonoBehaviour
				{
					public void Update() { }
				}

				public class Visible : MonoBehaviour
				{
					public void Update() { }
				}
			}
			""";

		var (generated, sourceText, _) = Build(source);
		Assert.NotNull(generated.Table("Tests.Visible"));
		Assert.Null(generated.Table("Tests.Container"));
		Assert.Null(generated.Table("Tests.Generic`1"));
		Assert.DoesNotContain("Hidden", sourceText);
		Assert.DoesNotContain("Generic`1", sourceText);
	}

	[Fact]
	public void GenericBaseWithPrivateCallbacksAndConstraintsWorks()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class ConstrainedBase<T> : MonoBehaviour where T : class, new()
				{
					private void OnEnable() { Tracker.Log.Add("Constrained.OnEnable:" + typeof(T).Name); }
				}

				public class DerivedConstrained : ConstrainedBase<DerivedArg> { }
				public class DerivedArg { }
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.DerivedConstrained")!;
			Assert.True((table.Messages & table.Flag("OnEnable")) != 0);
			table.InvokeMessage("Tests.DerivedConstrained", "OnEnable");
			Assert.Contains("Constrained.OnEnable:DerivedArg", Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void InvalidBaseHidingMatchesEngineReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class BaseHost : MonoBehaviour
				{
					public void Start() { Tracker.Log.Add("Base.Start"); }
					public void OnCollisionEnter(Collision collision) { Tracker.Log.Add("Base.Collision"); }
				}

				public class DerivedHost : BaseHost
				{
					public int Start() => 1;
					public void OnCollisionEnter(string wrong) { }
					public void Update(int ignored) { }
				}

				public class BaseWithUpdate : MonoBehaviour
				{
					public void Update() { Tracker.Log.Add("Base.Update"); }
				}

				public class DerivedWithInvalidOverload : BaseWithUpdate
				{
					public void Update(int ignored) { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var derived = generated.Table("Tests.DerivedHost")!;
			Assert.True((derived.Messages & derived.Flag("Start")) == 0);
			Assert.True((derived.Messages & derived.Flag("OnCollisionEnter")) == 0);

			var overload = generated.Table("Tests.DerivedWithInvalidOverload")!;
			Assert.True((overload.Messages & overload.Flag("Update")) != 0);
			overload.UpdateOne("Tests.DerivedWithInvalidOverload");
			Assert.Contains("Base.Update", Trace(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void UnsafeAndRefLikeSignaturesAreSkippedWithoutBreakingGeneration()
	{
		var source = """
			using System;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class UnsafeHost : MonoBehaviour
				{
					public unsafe void Awake(int* value) { }
					public void OnEnable(Span<int> value) { }
					public void Start(ref int value) { }
					public void Update() { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.UnsafeHost")!;
			Assert.True((table.Messages & table.Flag("Awake")) == 0);
			Assert.True((table.Messages & table.Flag("OnEnable")) == 0);
			Assert.True((table.Messages & table.Flag("Start")) == 0);
			Assert.True((table.Messages & table.Flag("Update")) != 0);
			Assert.DoesNotContain("int*", generated.Source);
			Assert.DoesNotContain("Span<", generated.Source);
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void StartRoutineIsUsedBySendMessage()
	{
		var source = """
			using System.Collections;
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Routine : MonoBehaviour
				{
					public IEnumerator Start() { yield break; }
					public IEnumerator Other() { yield break; }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.Routine")!;
			Assert.True(table.Send("Tests.Routine", "Start", null, out var called));
			Assert.True(called);
			Assert.Equal(0, StartCoroutineCalls(generated));
			Assert.True(table.SendMessage("Tests.Routine", "Start", null));
			Assert.True(table.SendMessage("Tests.Routine", "Other", null));
			Assert.Equal(2, StartCoroutineCalls(generated));
			return true;
		});

		Assert.True(result);
	}

	[Fact]
	public void TypeWithOnlyMultiArgumentMethodsStillGetsSendMessage()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class MultiOnly : MonoBehaviour
				{
					public void Many(int a, int b) { }
				}
			}
			""";

		var result = WithGenerated(source, generated =>
		{
			var table = generated.Table("Tests.MultiOnly")!;
			Assert.True(table.SendMessage("Tests.MultiOnly", "Many", new object[] { 1, 2 }));
			Assert.Contains("count:Many:1:2", Diagnostics(generated));
			return true;
		});

		Assert.True(result);
	}
}
