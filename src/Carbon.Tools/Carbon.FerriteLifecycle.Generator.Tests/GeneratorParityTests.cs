using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	private static readonly int[] PairValues = [1, 2];
	private static readonly string[] RandomLifecycleMessages = ["Awake", "OnEnable", "OnDisable", "OnDestroy", "OnApplicationQuit"];

	private sealed class ParityOutcome
	{
		public required List<string> Trace { get; init; }
		public required List<string> Diagnostics { get; init; }
		public required List<string> Results { get; init; }
		public required int StartCoroutineCalls { get; init; }
	}

	private static void AssertParity(string source, string typeName, Action<ScriptTable, List<string>> scenario)
	{
		AssertParityMany(source, (typeName, scenario));
	}

	private static void AssertParityMany(string source, params (string TypeName, Action<ScriptTable, List<string>> Scenario)[] cases)
	{
		AssertParityManySources([source], cases);
	}

	private static void AssertParityManySources(string[] sources, params (string TypeName, Action<ScriptTable, List<string>> Scenario)[] cases)
	{
		WithGenerated(sources, generated =>
		{
			foreach (var (typeName, scenario) in cases)
			{
				var generatedTable = generated.Table(typeName)!;
				var reflectionTable = generated.Reflection(typeName);
				Assert.Equal(reflectionTable.Messages, generatedTable.Messages);
				Assert.Equal(reflectionTable.CanCreate, generatedTable.CanCreate);
				Assert.Equal(reflectionTable.DefaultOrder, generatedTable.DefaultOrder);
				Assert.Equal(reflectionTable.DisallowMultiple, generatedTable.DisallowMultiple);
				Assert.Equal(reflectionTable.RequiredComponents, generatedTable.RequiredComponents);

				var expected = RunParityScenario(generated, reflectionTable, scenario);
				var actual = RunParityScenario(generated, generatedTable, scenario);
				Assert.Equal(expected.Trace, actual.Trace);
				Assert.Equal(expected.Diagnostics, actual.Diagnostics);
				Assert.Equal(expected.Results, actual.Results);
				Assert.Equal(expected.StartCoroutineCalls, actual.StartCoroutineCalls);
			}

			return true;
		});
	}

	private static ParityOutcome RunParityScenario(Generated generated, ScriptTable table, Action<ScriptTable, List<string>> scenario)
	{
		ResetRuntime(generated);
		var results = new List<string>();
		scenario(table, results);
		return new ParityOutcome
		{
			Trace = generated.Assembly.GetType("Tests.Tracker") == null ? [] : [.. Trace(generated)],
			Diagnostics = [.. Diagnostics(generated)],
			Results = results,
			StartCoroutineCalls = StartCoroutineCalls(generated)
		};
	}

	[Fact]
	public static void PrivateOverloadedVirtualAndSealedCallbacksMatchReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class PrivateBase : MonoBehaviour
				{
					private void Awake() { Tracker.Log.Add("base-private-awake"); }
					private void Execute(int value) { Tracker.Log.Add("base-private-int:" + value); }
					private void Execute(string value) { Tracker.Log.Add("base-private-string:" + value); }
					private void OnEnable() { Tracker.Log.Add("base-private-enable"); }
					protected virtual void Update() { Tracker.Log.Add("base-virtual-update"); }
				}

				public class PrivateMid : PrivateBase
				{
					private new void OnEnable() { Tracker.Log.Add("mid-private-enable"); }
					protected override void Update() { Tracker.Log.Add("mid-override-update"); }
					protected virtual void LateUpdate() { Tracker.Log.Add("mid-virtual-late"); }
				}

				public class PrivateDerived : PrivateMid
				{
					private void OnDisable() { Tracker.Log.Add("derived-private-disable"); }
					protected sealed override void LateUpdate() { Tracker.Log.Add("derived-sealed-late"); }
					private void OnCollisionEnter(Collision collision) { Tracker.Log.Add("derived-private-collision:" + collision.Id); }
				}

				public class NewBase : MonoBehaviour
				{
					public void Awake() { Tracker.Log.Add("newbase-awake"); }
					public void Hit(int value) { Tracker.Log.Add("newbase-hit:" + value); }
				}

				public class NewDerived : NewBase
				{
					public new void Awake() { Tracker.Log.Add("newderived-awake"); }
					public new void Hit(int value) { Tracker.Log.Add("newderived-hit:" + value); }
				}

				public class SealedBase : MonoBehaviour
				{
					protected virtual void OnEnable() { Tracker.Log.Add("sealedbase-enable"); }
				}

				public class SealedMid : SealedBase
				{
					protected sealed override void OnEnable() { Tracker.Log.Add("sealedmid-enable"); }
				}

				public class SealedDerived : SealedMid
				{
				}
			}
			""";

		AssertParityMany(
			source,
			("Tests.PrivateDerived", (table, results) =>
			{
				var target = table.CreateInstance("Tests.PrivateDerived");
				table.UpdateOne(target);
				table.LateUpdateOne(target);
				table.InvokeMessage(target, "Awake");
				table.InvokeMessage(target, "OnEnable");
				table.InvokeMessage(target, "OnDisable");
				var collision = table.CreateInstance("Ferrite.Collision");
				collision.GetType().GetField("Id")!.SetValue(collision, 3);
				table.InvokeWith(target, "OnCollisionEnter", collision);
				results.Add("msg-int:" + table.SendMessage(target, "Execute", 5));
				results.Add("msg-string:" + table.SendMessage(target, "Execute", "x"));
				results.Add("send-int:" + table.Send(target, "Execute", 5, out var called) + ":" + called);
				results.Add("send-string:" + table.Send(target, "Execute", "x", out called) + ":" + called);
				results.Add("send-awake:" + table.Send(target, "Awake", null, out called) + ":" + called);
				results.Add("msg-collision:" + table.SendMessage(target, "OnCollisionEnter", collision));
				results.Add("send-collision:" + table.Send(target, "OnCollisionEnter", collision, out called) + ":" + called);
			}
		),
			("Tests.NewDerived", (table, results) =>
			{
				var target = table.CreateInstance("Tests.NewDerived");
				table.InvokeMessage(target, "Awake");
				results.Add("send-awake:" + table.Send(target, "Awake", null, out var called) + ":" + called);
				results.Add("send-hit:" + table.Send(target, "Hit", 7, out called) + ":" + called);
				results.Add("msg-hit:" + table.SendMessage(target, "Hit", 7));
			}
		),
			("Tests.SealedDerived", (table, results) =>
			{
				var target = table.CreateInstance("Tests.SealedDerived");
				table.InvokeMessage(target, "OnEnable");
				results.Add("send-enable:" + table.Send(target, "OnEnable", null, out var called) + ":" + called);
				results.Add("msg-enable:" + table.SendMessage(target, "OnEnable", null));
			}
		));
	}

	[Fact]
	public static void GenericHoldersWithShadowingAndConstraintsMatchReflection()
	{
		var source = """
			using System;
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Outer<T> where T : class, new()
				{
					public class GenericBase<T, U> : MonoBehaviour
						where T : struct, IComparable<T>
						where U : class, IEnumerable<T>, new()
					{
						public void Awake() { Tracker.Log.Add("generic-awake"); }
						private void OnEnable() { Tracker.Log.Add("generic-enable:" + typeof(T).Name + ":" + typeof(U).Name); }
						public void Inner(T value) { Tracker.Log.Add("inner:" + value); }
						public void OuterValue(U value) { var count = 0; foreach (var item in value) count++; Tracker.Log.Add("outer:" + count); }
						public void Many(T[] values) { Tracker.Log.Add("many:" + values.Length); }
					}
				}

				public class DerivedShadow : Outer<object>.GenericBase<int, List<int>> { }

				public class MultiLevel<T> where T : struct
				{
					public class Mid<U> where U : class
					{
						public class Deep<V> : MonoBehaviour where V : unmanaged
						{
							public void Awake() { Tracker.Log.Add("deep-awake:" + typeof(T).Name + ":" + typeof(U).Name + ":" + typeof(V).Name); }
							private void OnEnable() { Tracker.Log.Add("deep-enable"); }
							public void Take(V value) { Tracker.Log.Add("deep-take:" + value); }
						}
					}
				}

				public class DerivedDeep : MultiLevel<int>.Mid<string>.Deep<long> { }
			}
			""";

		AssertParityMany(
			source,
			("Tests.DerivedShadow", (table, results) =>
			{
				var target = table.CreateInstance("Tests.DerivedShadow");
				table.InvokeMessage(target, "Awake");
				table.InvokeMessage(target, "OnEnable");
				results.Add("msg-inner:" + table.SendMessage(target, "Inner", 7));
				results.Add("msg-outer:" + table.SendMessage(target, "OuterValue", new List<int> { 1, 2, 3 }));
				results.Add("msg-many-array:" + table.SendMessage(target, "Many", PairValues));
				results.Add("msg-many-scalar:" + table.SendMessage(target, "Many", 5));
				results.Add("send-inner:" + table.Send(target, "Inner", 7, out var called) + ":" + called);
				results.Add("send-many:" + table.Send(target, "Many", PairValues, out called) + ":" + called);
			}
		),
			("Tests.DerivedDeep", (table, results) =>
			{
				var target = table.CreateInstance("Tests.DerivedDeep");
				table.InvokeMessage(target, "Awake");
				table.InvokeMessage(target, "OnEnable");
				results.Add("msg-take:" + table.SendMessage(target, "Take", 9L));
				results.Add("send-take:" + table.Send(target, "Take", 9L, out var called) + ":" + called);
			}
		));
	}

	[Fact]
	public static void FlagOnlyHidingAndMalformedDeclarationsMatchReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class FocusBase : MonoBehaviour
				{
					public void OnApplicationFocus(bool focused) { Tracker.Log.Add("focus:" + focused); }
				}

				public class FocusDerivedInvalidParam : FocusBase
				{
					public void OnApplicationFocus(string wrong) { Tracker.Log.Add("wrong-focus"); }
				}

				public class FocusDerivedZero : FocusBase
				{
					public void OnApplicationFocus() { Tracker.Log.Add("zero-focus"); }
				}

				public class VisibleBase : MonoBehaviour
				{
					public void OnBecameVisible() { Tracker.Log.Add("visible"); }
				}

				public class VisibleDerivedInvalidParam : VisibleBase
				{
					public void OnBecameVisible(int wrong) { Tracker.Log.Add("wrong-visible"); }
				}

				public class VisibleDerivedReturn : VisibleBase
				{
					public int OnBecameVisible() { Tracker.Log.Add("visible-int"); return 1; }
				}

				public class InvisibleBase : MonoBehaviour
				{
					public void OnBecameInvisible() { Tracker.Log.Add("invisible"); }
				}

				public class InvisibleDerivedInvalidParam : InvisibleBase
				{
					public void OnBecameInvisible(string wrong) { Tracker.Log.Add("wrong-invisible"); }
				}

				public class AnimatorBase : MonoBehaviour
				{
					public void OnAnimatorMove() { Tracker.Log.Add("animator"); }
				}

				public class AnimatorDerivedInvalidParam : AnimatorBase
				{
					public void OnAnimatorMove(int wrong) { Tracker.Log.Add("wrong-animator"); }
				}

				public class AnimatorDerivedReturn : AnimatorBase
				{
					public int OnAnimatorMove() { Tracker.Log.Add("animator-int"); return 1; }
				}
			}
			""";

		var cases = new List<(string, Action<ScriptTable, List<string>>)>();
		foreach (var typeName in new[]
		{
			"Tests.FocusBase",
			"Tests.FocusDerivedInvalidParam",
			"Tests.FocusDerivedZero"
		})
		{
			cases.Add((typeName, (table, results) =>
			{
				var target = table.CreateInstance(typeName);
				results.Add("msg:" + table.SendMessage(target, "OnApplicationFocus", true));
				results.Add("send:" + table.Send(target, "OnApplicationFocus", true, out var called) + ":" + called);
			}
			));
		}

		foreach (var typeName in new[]
		{
			"Tests.VisibleBase",
			"Tests.VisibleDerivedInvalidParam",
			"Tests.VisibleDerivedReturn"
		})
		{
			cases.Add((typeName, (table, results) =>
			{
				var target = table.CreateInstance(typeName);
				results.Add("msg:" + table.SendMessage(target, "OnBecameVisible", null));
				results.Add("send:" + table.Send(target, "OnBecameVisible", null, out var called) + ":" + called);
			}
			));
		}

		foreach (var typeName in new[]
		{
			"Tests.InvisibleBase",
			"Tests.InvisibleDerivedInvalidParam"
		})
		{
			cases.Add((typeName, (table, results) =>
			{
				var target = table.CreateInstance(typeName);
				results.Add("msg:" + table.SendMessage(target, "OnBecameInvisible", null));
			}
			));
		}

		foreach (var typeName in new[]
		{
			"Tests.AnimatorBase",
			"Tests.AnimatorDerivedInvalidParam",
			"Tests.AnimatorDerivedReturn"
		})
		{
			cases.Add((typeName, (table, results) =>
			{
				var target = table.CreateInstance(typeName);
				results.Add("msg:" + table.SendMessage(target, "OnAnimatorMove", null));
			}
			));
		}

		AssertParityMany(source, [.. cases]);
	}

	[Fact]
	public static void SendAndSendMessageAmbiguousOverloadsMatchReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public interface IA { }
				public interface IB { }
				public interface IDerived : IA { }
				public class Both : IA, IB { }
				public class Impl : IDerived { }

				public class Ambiguous : MonoBehaviour
				{
					public void Hit(IA value) { Tracker.Log.Add("IA"); }
					public void Hit(IB value) { Tracker.Log.Add("IB"); }
				}

				public class Specific : MonoBehaviour
				{
					public void Hit(IA value) { Tracker.Log.Add("IA"); }
					public void Hit(IDerived value) { Tracker.Log.Add("IDerived"); }
				}

				public class MixedArity : MonoBehaviour
				{
					public void Zero() { Tracker.Log.Add("zero"); }
					public void Zero(int value) { Tracker.Log.Add("zero-int:" + value); }
				}

				public class TwoFirst : MonoBehaviour
				{
					public void Many(int a, int b) { Tracker.Log.Add("many:" + a + ":" + b); }
					public void Many(int value) { Tracker.Log.Add("one:" + value); }
				}

				public class BaseOverloads : MonoBehaviour
				{
					private void Target(int value) { Tracker.Log.Add("base-private:" + value); }
					public void Target(string value) { Tracker.Log.Add("base-string:" + value); }
				}

				public class DerivedOverloads : BaseOverloads
				{
					public void Target(object value) { Tracker.Log.Add("derived-object"); }
				}

				public class ParamsHost : MonoBehaviour
				{
					public void Take(params object[] values) { Tracker.Log.Add("params:" + values.Length + ":" + values[0]); }
					public void Take(string value) { Tracker.Log.Add("string:" + value); }
				}

				public class ParamsOnly : MonoBehaviour
				{
					public void Take(params object[] values) { Tracker.Log.Add("params:" + values.Length + ":" + values[0]); }
				}

				public class ByRefHost : MonoBehaviour
				{
					public void Ref(ref int value) { Tracker.Log.Add("ref:" + value); }
				}
			}
			""";

		AssertParityMany(
			source,
			("Tests.Ambiguous", (table, results) =>
			{
				var target = table.CreateInstance("Tests.Ambiguous");
				var both = table.CreateInstance("Tests.Both");
				results.Add("msg:" + table.SendMessage(target, "Hit", both));
				results.Add("send:" + table.Send(target, "Hit", both, out var called) + ":" + called);
			}
		),
			("Tests.Specific", (table, results) =>
			{
				var target = table.CreateInstance("Tests.Specific");
				var impl = table.CreateInstance("Tests.Impl");
				results.Add("msg:" + table.SendMessage(target, "Hit", impl));
				results.Add("send:" + table.Send(target, "Hit", impl, out var called) + ":" + called);
			}
		),
			("Tests.MixedArity", (table, results) =>
			{
				var target = table.CreateInstance("Tests.MixedArity");
				results.Add("msg-null:" + table.SendMessage(target, "Zero", null));
				results.Add("msg-value:" + table.SendMessage(target, "Zero", 5));
				results.Add("send-value:" + table.Send(target, "Zero", 5, out var called) + ":" + called);
				results.Add("send-null:" + table.Send(target, "Zero", null, out called) + ":" + called);
			}
		),
			("Tests.TwoFirst", (table, results) =>
			{
				var target = table.CreateInstance("Tests.TwoFirst");
				results.Add("msg-null:" + table.SendMessage(target, "Many", null));
				results.Add("msg-value:" + table.SendMessage(target, "Many", 5));
				results.Add("send-value:" + table.Send(target, "Many", 5, out var called) + ":" + called);
			}
		),
			("Tests.DerivedOverloads", (table, results) =>
			{
				var target = table.CreateInstance("Tests.DerivedOverloads");
				results.Add("msg-int:" + table.SendMessage(target, "Target", 5));
				results.Add("msg-string:" + table.SendMessage(target, "Target", "x"));
				results.Add("send-int:" + table.Send(target, "Target", 5, out var called) + ":" + called);
			}
		),
			("Tests.ParamsHost", (table, results) =>
			{
				var target = table.CreateInstance("Tests.ParamsHost");
				results.Add("msg-string:" + table.SendMessage(target, "Take", "x"));
				results.Add("msg-array:" + table.SendMessage(target, "Take", new object[] { "a" }));
				results.Add("send-string:" + table.Send(target, "Take", "x", out var called) + ":" + called);
				results.Add("send-array:" + table.Send(target, "Take", new object[] { "a" }, out called) + ":" + called);
			}
		),
			("Tests.ParamsOnly", (table, results) =>
			{
				var target = table.CreateInstance("Tests.ParamsOnly");
				results.Add("msg-scalar:" + table.SendMessage(target, "Take", "x"));
				results.Add("msg-null:" + table.SendMessage(target, "Take", null));
				results.Add("send-scalar:" + table.Send(target, "Take", "x", out var called) + ":" + called);
				results.Add("send-array:" + table.Send(target, "Take", new object[] { "a" }, out called) + ":" + called);
			}
		),
			("Tests.ByRefHost", (table, results) =>
			{
				var target = table.CreateInstance("Tests.ByRefHost");
				results.Add("msg:" + table.SendMessage(target, "Ref", 5));
				results.Add("send:" + table.Send(target, "Ref", 5, out var called) + ":" + called);
			}
		));
	}

	[Fact]
	public static void RandomCallbackCombinationsMatchReflection()
	{
		var pool = new (string Name, string Parameters, string Log)[]
		{
			("Awake", "", "awake"),
			("Start", "", "start"),
			("Update", "", "update"),
			("FixedUpdate", "", "fixed"),
			("LateUpdate", "", "late"),
			("OnEnable", "", "enable"),
			("OnDisable", "", "disable"),
			("OnDestroy", "", "destroy"),
			("OnApplicationQuit", "", "quit"),
			("OnCollisionEnter", "Collision value", "collision"),
			("OnTriggerEnter", "Collider value", "trigger"),
			("OnJointBreak", "float value", "joint"),
			("Take", "int value", "take-int"),
			("Take", "string value", "take-string"),
			("Echo", "int? value", "echo-nullable"),
			("Echo", "int value", "echo-int"),
			("Ping", "object value", "ping-object"),
			("Ping", "string value", "ping-string")
		};

		for (var iteration = 0; iteration < 5; iteration++)
		{
			var random = new Random(1000 + iteration);
			var selected = new HashSet<string>(StringComparer.Ordinal);
			var methods = new List<string>();
			foreach (var (name, parameters, log) in pool.OrderBy(_ => random.Next()))
			{
				var key = name + "(" + parameters + ")";
				if (!selected.Add(key))
				{
					continue;
				}

				if (methods.Count >= 12)
				{
					break;
				}

				var visibility = random.Next(3) == 0 ? "private" : "public";
				methods.Add($"\t\t\t\t{visibility} void {name}({parameters}) {{ Tracker.Log.Add(\"{log}\"); }}");
			}

			var source = "using System.Collections.Generic;\n"
				+ "using Ferrite;\n"
				+ "using Ferrite.Lifecycle;\n"
				+ "namespace Tests\n"
				+ "{\n"
				+ "\tpublic static class Tracker { public static List<string> Log = new List<string>(); }\n"
				+ "\tpublic class FuzzHost : MonoBehaviour\n"
				+ "\t{\n"
				+ string.Join("\n", methods)
				+ "\n\t}\n"
				+ "}\n";

			AssertParity(source, "Tests.FuzzHost", (table, results) =>
			{
				var target = table.CreateInstance("Tests.FuzzHost");
				table.UpdateOne(target);
				foreach (var name in RandomLifecycleMessages)
				{
					table.InvokeMessage(target, name);
				}

				results.Add("msg-take-int:" + table.SendMessage(target, "Take", 5));
				results.Add("msg-take-string:" + table.SendMessage(target, "Take", "x"));
				results.Add("msg-echo-int:" + table.SendMessage(target, "Echo", 5));
				results.Add("msg-echo-null:" + table.SendMessage(target, "Echo", null));
				results.Add("msg-collision:" + table.SendMessage(target, "OnCollisionEnter", null));
				results.Add("send-take-int:" + table.Send(target, "Take", 5, out var intCalled) + ":" + intCalled);
				results.Add("send-take-string:" + table.Send(target, "Take", "x", out var stringCalled) + ":" + stringCalled);
			});
		}
	}

	[Fact]
	public static void PartialDeclarationMetadataOrderMatchesReflection()
	{
		var first = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }
				public interface IA { }
				public interface IB { }

				public partial class PartialHost : MonoBehaviour
				{
					public void Take(IB value) { Tracker.Log.Add("IB"); }
				}
			}
			""";
		var second = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public partial class PartialHost
				{
					public void Take(IA value) { Tracker.Log.Add("IA"); }
				}
			}
			""";

		AssertParityManySources(
			[first, second],
			("Tests.PartialHost", (table, results) =>
			{
				var target = table.CreateInstance("Tests.PartialHost");
				results.Add("msg:" + table.SendMessage(target, "Take", null));
				results.Add("send:" + table.Send(target, "Take", null, out var called) + ":" + called);
			}
		));
	}

	[Fact]
	public static void CollectLevelsNewOverrideSealedAndAbstractMatchReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public abstract class AbstractBase : MonoBehaviour
				{
					public abstract void Update();
					public void Awake() { Tracker.Log.Add("abstractbase-awake"); }
					public virtual void OnEnable() { Tracker.Log.Add("abstractbase-enable"); }
				}

				public abstract class AbstractMid : AbstractBase
				{
					public override void Update() { Tracker.Log.Add("abstractmid-update"); }
					public override void OnEnable() { Tracker.Log.Add("abstractmid-enable"); }
				}

				public class ConcreteDerived : AbstractMid
				{
					public sealed override void Update() { Tracker.Log.Add("concretederived-update"); }
				}

				public class ConcreteInherited : AbstractMid
				{
				}

				public class NewBase : MonoBehaviour
				{
					public void OnEnable() { Tracker.Log.Add("newbase-enable"); }
					public void Update() { Tracker.Log.Add("newbase-update"); }
				}

				public class NewDerived : NewBase
				{
					public new void OnEnable() { Tracker.Log.Add("newderived-enable"); }
					public new void Update() { Tracker.Log.Add("newderived-update"); }
				}
			}
			""";

		AssertParityMany(
			source,
			("Tests.AbstractBase", (table, results) => { }
		),
			("Tests.AbstractMid", (table, results) => { }
		),
			("Tests.ConcreteDerived", (table, results) =>
			{
				var target = table.CreateInstance("Tests.ConcreteDerived");
				table.UpdateOne(target);
				table.InvokeMessage(target, "Awake");
				table.InvokeMessage(target, "OnEnable");
				results.Add("send-update:" + table.Send(target, "Update", null, out var called) + ":" + called);
				results.Add("msg-update:" + table.SendMessage(target, "Update", null));
				results.Add("msg-enable:" + table.SendMessage(target, "OnEnable", null));
			}
		),
			("Tests.ConcreteInherited", (table, results) =>
			{
				var target = table.CreateInstance("Tests.ConcreteInherited");
				table.UpdateOne(target);
				table.InvokeMessage(target, "OnEnable");
				results.Add("msg-update:" + table.SendMessage(target, "Update", null));
			}
		),
			("Tests.NewDerived", (table, results) =>
			{
				var target = table.CreateInstance("Tests.NewDerived");
				table.UpdateOne(target);
				table.InvokeMessage(target, "OnEnable");
				results.Add("send-update:" + table.Send(target, "Update", null, out var called) + ":" + called);
				results.Add("msg-update:" + table.SendMessage(target, "Update", null));
				results.Add("msg-enable:" + table.SendMessage(target, "OnEnable", null));
			}
		));
	}
}
