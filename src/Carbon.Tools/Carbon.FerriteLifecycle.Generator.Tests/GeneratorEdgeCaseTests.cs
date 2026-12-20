using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	[Fact]
	public void LifecycleSignaturesAndHidingMatchReflection()
	{
		var source = """
			using System;
			using System.Collections.Generic;
			using System.Globalization;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class AllValidLifecycle : MonoBehaviour
				{
					public void Awake() { Tracker.Log.Add("Awake"); }
					public void OnEnable() { Tracker.Log.Add("OnEnable"); }
					public void OnDisable() { Tracker.Log.Add("OnDisable"); }
					public void OnDestroy() { Tracker.Log.Add("OnDestroy"); }
					public void OnApplicationQuit() { Tracker.Log.Add("OnApplicationQuit"); }
					public void OnBeforeTransformParentChanged() { Tracker.Log.Add("BeforeParent"); }
					public void OnTransformParentChanged() { Tracker.Log.Add("Parent"); }
					public void OnTransformChildrenChanged() { Tracker.Log.Add("Children"); }
					public void FixedUpdate() { Tracker.Log.Add("FixedUpdate"); }
					public void Update() { Tracker.Log.Add("Update"); }
					public void LateUpdate() { Tracker.Log.Add("LateUpdate"); }
					public void OnCollisionEnter(Collision collision) { Tracker.Log.Add("ColEnter:" + collision.Id); }
					public void OnCollisionStay(Collision collision) { Tracker.Log.Add("ColStay:" + collision.Id); }
					public void OnCollisionExit() { Tracker.Log.Add("ColExit"); }
					public void OnTriggerEnter(Collider collider) { Tracker.Log.Add("TrigEnter:" + collider.Id); }
					public void OnTriggerStay(Collider collider) { Tracker.Log.Add("TrigStay:" + collider.Id); }
					public void OnTriggerExit() { Tracker.Log.Add("TrigExit"); }
					public void OnJointBreak(float force) { Tracker.Log.Add("Joint:" + force.ToString(CultureInfo.InvariantCulture)); }
				}

				public class AllInvalidLifecycle : MonoBehaviour
				{
					public int Awake() => 1;
					public string OnEnable() => "x";
					public int OnDisable() => 1;
					public int OnDestroy() => 1;
					public int OnApplicationQuit() => 1;
					public int OnBeforeTransformParentChanged() => 1;
					public int OnTransformParentChanged() => 1;
					public int OnTransformChildrenChanged() => 1;
					public int FixedUpdate() => 1;
					public int Update() => 1;
					public int LateUpdate() => 1;
					public int Start() => 1;
					public int OnCollisionEnter(Collision collision) => 1;
					public int OnCollisionStay(Collision collision) => 1;
					public int OnCollisionExit(Collision collision) => 1;
					public int OnTriggerEnter(Collider collider) => 1;
					public int OnTriggerStay(Collider collider) => 1;
					public int OnTriggerExit(Collider collider) => 1;
					public int OnJointBreak(float force) => 1;
				}

				public class InvalidParamLifecycle : MonoBehaviour
				{
					public void Awake(int value) { }
					public void OnEnable(int value) { }
					public void OnDisable(int value) { }
					public void OnDestroy(int value) { }
					public void OnApplicationQuit(int value) { }
					public void OnBeforeTransformParentChanged(int value) { }
					public void OnTransformParentChanged(int value) { }
					public void OnTransformChildrenChanged(int value) { }
					public void FixedUpdate(int value) { }
					public void Update(int value) { }
					public void LateUpdate(int value) { }
					public void Start(int value) { }
					public void OnCollisionEnter() { Tracker.Log.Add("ColZero"); }
					public void OnCollisionStay(string wrong) { }
					public void OnCollisionExit(Collision collision, int extra) { }
					public void OnTriggerEnter(Collider collider, int extra) { }
					public void OnTriggerStay() { Tracker.Log.Add("TrigStayZero"); }
					public void OnTriggerExit(int wrong) { }
					public void OnJointBreak() { Tracker.Log.Add("JointZero"); }
				}

				public class ValidZeroArgPhysics : MonoBehaviour
				{
					public void OnCollisionEnter() { Tracker.Log.Add("ColZero"); }
					public void OnCollisionStay() { Tracker.Log.Add("ColStayZero"); }
					public void OnCollisionExit() { Tracker.Log.Add("ColExitZero"); }
					public void OnTriggerEnter() { Tracker.Log.Add("TrigZero"); }
					public void OnTriggerStay() { Tracker.Log.Add("TrigStayZero"); }
					public void OnTriggerExit() { Tracker.Log.Add("TrigExitZero"); }
					public void OnJointBreak() { Tracker.Log.Add("JointZero"); }
				}

				public class BaseCallbacks : MonoBehaviour
				{
					public void Update() { Tracker.Log.Add("Base.Update"); }
					public void Start() { Tracker.Log.Add("Base.Start"); }
					public void OnCollisionEnter(Collision collision) { Tracker.Log.Add("Base.Col:" + collision.Id); }
					public void OnJointBreak(float force) { Tracker.Log.Add("Base.Joint"); }
				}

				public class DerivedInvalidHides : BaseCallbacks
				{
					public int Update() => 1;
					public int Start() => 1;
					public string OnCollisionEnter(Collision collision) => "wrong";
					public int OnJointBreak(float force) => 1;
				}

				public class DerivedOverloadDoesNotHide : BaseCallbacks
				{
					public void Update(int value) { }
					public void OnCollisionEnter(string wrong) { }
					public void OnJointBreak(string wrong) { }
				}
			}
			""";

		AssertParityMany(
			source,
			("Tests.AllValidLifecycle", (table, results) =>
			{
				var target = table.CreateInstance("Tests.AllValidLifecycle");
				foreach (var message in new[]
				{
					"Awake", "OnEnable", "OnDisable", "OnDestroy", "OnApplicationQuit",
					"OnBeforeTransformParentChanged", "OnTransformParentChanged", "OnTransformChildrenChanged"
				})
				{
					table.InvokeMessage(target, message);
				}
				table.FixedUpdateOne(target);
				table.UpdateOne(target);
				table.LateUpdateOne(target);
				var collision = table.CreateInstance("Ferrite.Collision");
				collision.GetType().GetField("Id")!.SetValue(collision, 1);
				var collider = table.CreateInstance("Ferrite.Collider");
				collider.GetType().GetField("Id")!.SetValue(collider, 2);
				table.InvokeWith(target, "OnCollisionEnter", collision);
				table.InvokeWith(target, "OnCollisionStay", collision);
				table.InvokeWith(target, "OnCollisionExit", null);
				table.InvokeWith(target, "OnTriggerEnter", collider);
				table.InvokeWith(target, "OnTriggerStay", collider);
				table.InvokeWith(target, "OnTriggerExit", null);
				table.InvokeWith(target, "OnJointBreak", 12.5f);
				results.Add("msg:" + table.SendMessage(target, "Update", null));
				results.Add("send:" + table.Send(target, "Update", null, out var called) + ":" + called);
			}),
			("Tests.AllInvalidLifecycle", (table, results) =>
			{
				var target = table.CreateInstance("Tests.AllInvalidLifecycle");
				foreach (var message in new[]
				{
					"Awake", "OnEnable", "OnDisable", "OnDestroy", "OnApplicationQuit",
					"OnBeforeTransformParentChanged", "OnTransformParentChanged", "OnTransformChildrenChanged", "Start"
				})
				{
					table.InvokeMessage(target, message);
				}
				table.FixedUpdateOne(target);
				table.UpdateOne(target);
				table.LateUpdateOne(target);
				var collision = table.CreateInstance("Ferrite.Collision");
				var collider = table.CreateInstance("Ferrite.Collider");
				table.InvokeWith(target, "OnCollisionEnter", collision);
				table.InvokeWith(target, "OnCollisionStay", collision);
				table.InvokeWith(target, "OnCollisionExit", collision);
				table.InvokeWith(target, "OnTriggerEnter", collider);
				table.InvokeWith(target, "OnTriggerStay", collider);
				table.InvokeWith(target, "OnTriggerExit", collider);
				table.InvokeWith(target, "OnJointBreak", 1f);
			}),
			("Tests.InvalidParamLifecycle", (table, results) =>
			{
				var target = table.CreateInstance("Tests.InvalidParamLifecycle");
				table.InvokeWith(target, "OnCollisionEnter", null);
				table.InvokeWith(target, "OnTriggerStay", null);
				table.InvokeWith(target, "OnJointBreak", 2f);
				results.Add("col:" + table.SendMessage(target, "OnCollisionEnter", null));
				results.Add("col-arg:" + table.SendMessage(target, "OnCollisionEnter", table.CreateInstance("Ferrite.Collision")));
				results.Add("stay:" + table.SendMessage(target, "OnCollisionStay", null));
				results.Add("exit:" + table.SendMessage(target, "OnCollisionExit", null));
				results.Add("trig:" + table.SendMessage(target, "OnTriggerEnter", null));
				results.Add("trig-stay:" + table.SendMessage(target, "OnTriggerStay", null));
				results.Add("trig-exit:" + table.SendMessage(target, "OnTriggerExit", 1));
				results.Add("joint:" + table.SendMessage(target, "OnJointBreak", 1f));
			}),
			("Tests.ValidZeroArgPhysics", (table, results) =>
			{
				var target = table.CreateInstance("Tests.ValidZeroArgPhysics");
				table.InvokeWith(target, "OnCollisionEnter", null);
				table.InvokeWith(target, "OnCollisionStay", null);
				table.InvokeWith(target, "OnCollisionExit", null);
				table.InvokeWith(target, "OnTriggerEnter", null);
				table.InvokeWith(target, "OnTriggerStay", null);
				table.InvokeWith(target, "OnTriggerExit", null);
				table.InvokeWith(target, "OnJointBreak", 3f);
				foreach (var name in new[]
				{
					"OnCollisionEnter", "OnCollisionStay", "OnCollisionExit",
					"OnTriggerEnter", "OnTriggerStay", "OnTriggerExit", "OnJointBreak"
				})
				{
					results.Add(name + ":" + table.SendMessage(target, name, name == "OnJointBreak" ? 3f : null));
				}
			}),
			("Tests.DerivedInvalidHides", (table, results) =>
			{
				var target = table.CreateInstance("Tests.DerivedInvalidHides");
				table.UpdateOne(target);
				table.InvokeMessage(target, "Start");
				var collision = table.CreateInstance("Ferrite.Collision");
				collision.GetType().GetField("Id")!.SetValue(collision, 4);
				table.InvokeWith(target, "OnCollisionEnter", collision);
				table.InvokeWith(target, "OnJointBreak", 2f);
				results.Add("update:" + table.SendMessage(target, "Update", null));
				results.Add("start:" + table.SendMessage(target, "Start", null));
				results.Add("col:" + table.SendMessage(target, "OnCollisionEnter", collision));
				results.Add("joint:" + table.SendMessage(target, "OnJointBreak", 2f));
			}),
			("Tests.DerivedOverloadDoesNotHide", (table, results) =>
			{
				var target = table.CreateInstance("Tests.DerivedOverloadDoesNotHide");
				table.UpdateOne(target);
				table.InvokeMessage(target, "Start");
				var collision = table.CreateInstance("Ferrite.Collision");
				collision.GetType().GetField("Id")!.SetValue(collision, 5);
				table.InvokeWith(target, "OnCollisionEnter", collision);
				table.InvokeWith(target, "OnJointBreak", 2f);
				results.Add("update:" + table.SendMessage(target, "Update", null));
				results.Add("start:" + table.SendMessage(target, "Start", null));
				results.Add("col:" + table.SendMessage(target, "OnCollisionEnter", collision));
				results.Add("joint:" + table.SendMessage(target, "OnJointBreak", 2f));
			}));
	}

	[Fact]
	public void ReturnByRefCallbacksMatchReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class RefBase : MonoBehaviour
				{
					public void Update() { Tracker.Log.Add("base-update"); }
					public void Awake() { Tracker.Log.Add("base-awake"); }
					public void OnCollisionEnter(Collision collision) { Tracker.Log.Add("base-col"); }
					public void Echo() { Tracker.Log.Add("base-echo"); }
				}

				public class RefDerived : RefBase
				{
					private int _value = 5;
					public new ref int Update() { Tracker.Log.Add("derived-ref-update"); return ref _value; }
					public new ref int Awake() { Tracker.Log.Add("derived-ref-awake"); return ref _value; }
					public new ref readonly int LateUpdate() { Tracker.Log.Add("derived-ref-readonly-late"); return ref _value; }
					public new ref int Echo() { Tracker.Log.Add("derived-ref-echo"); return ref _value; }
					public new ref int OnCollisionEnter(Collision collision) { Tracker.Log.Add("derived-ref-col"); return ref _value; }
				}
			}
			""";

		AssertParity(source, "Tests.RefDerived", (table, results) =>
		{
			var target = table.CreateInstance("Tests.RefDerived");
			table.UpdateOne(target);
			table.LateUpdateOne(target);
			table.InvokeMessage(target, "Awake");
			var collision = table.CreateInstance("Ferrite.Collision");
			table.InvokeWith(target, "OnCollisionEnter", collision);
			results.Add("send-update:" + table.Send(target, "Update", null, out var called) + ":" + called);
			results.Add("msg-update:" + table.SendMessage(target, "Update", null));
			results.Add("send-echo:" + table.Send(target, "Echo", null, out called) + ":" + called);
			results.Add("msg-echo:" + table.SendMessage(target, "Echo", null));
			results.Add("msg-col:" + table.SendMessage(target, "OnCollisionEnter", collision));
		});
	}

	[Fact]
	public void StartRoutineSemanticsMatchReflection()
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

				public class RoutineHost : MonoBehaviour
				{
					public IEnumerator Start()
					{
						Tracker.Log.Add("start");
						yield return null;
						Tracker.Log.Add("start-after");
					}

					public IEnumerator Other()
					{
						Tracker.Log.Add("other");
						yield return null;
					}

					public CustomEnumerator Custom() => new CustomEnumerator();
					public IEnumerator<int> Generic() { yield break; }
				}

				public class CustomEnumerator : IEnumerator
				{
					public object Current => null;
					public bool MoveNext() { Tracker.Log.Add("custom-move"); return false; }
					public void Reset() { }
				}

				public class BaseStart : MonoBehaviour
				{
					public void Start() { Tracker.Log.Add("base-start"); }
				}

				public class RefStartDerived : BaseStart
				{
					private IEnumerator _routine;
					public new ref IEnumerator Start() { Tracker.Log.Add("ref-start"); return ref _routine; }
				}
			}
			""";

		AssertParityMany(
			source,
			("Tests.RoutineHost", (table, results) =>
			{
				var target = table.CreateInstance("Tests.RoutineHost");
				table.InvokeMessage(target, "Start");
				results.Add("send-start:" + table.Send(target, "Start", null, out var called) + ":" + called);
				results.Add("msg-start:" + table.SendMessage(target, "Start", null));
				results.Add("msg-other:" + table.SendMessage(target, "Other", null));
				results.Add("msg-custom:" + table.SendMessage(target, "Custom", null));
				results.Add("msg-generic:" + table.SendMessage(target, "Generic", null));

				var routineTarget = table.CreateInstance("Tests.RoutineHost");
				var routine = table.StartRoutine(routineTarget) as IEnumerator;
				results.Add("routine-null:" + (routine == null));
				if (routine != null)
				{
					while (routine.MoveNext())
					{
					}
				}
			}),
			("Tests.RefStartDerived", (table, results) =>
			{
				var target = table.CreateInstance("Tests.RefStartDerived");
				table.InvokeMessage(target, "Start");
				results.Add("msg-start:" + table.SendMessage(target, "Start", null));
				results.Add("send-start:" + table.Send(target, "Start", null, out var called) + ":" + called);
			}));
	}

	[Fact]
	public void CrossParameterGenericConstraintsMatchReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class ArgBase { }
				public class ArgDerived : ArgBase { }

				public class CrossBase<T, U> : MonoBehaviour
					where T : class
					where U : T, new()
				{
					public void Awake() { Tracker.Log.Add("cross-awake"); }
					public void TakeT(T value) { Tracker.Log.Add("T:" + value.GetType().Name); }
					public void TakeU(U value) { Tracker.Log.Add("U:" + value.GetType().Name); }
				}

				public class DerivedCross : CrossBase<ArgBase, ArgDerived> { }

				public class NotNullBase<T> : MonoBehaviour where T : notnull
				{
					public void Take(T value) { Tracker.Log.Add("notnull:" + value); }
				}

				public class DerivedNotNull : NotNullBase<string> { }
			}
			""";

		AssertParityMany(
			source,
			("Tests.DerivedCross", (table, results) =>
			{
				var target = table.CreateInstance("Tests.DerivedCross");
				table.InvokeMessage(target, "Awake");
				var baseArg = table.CreateInstance("Tests.ArgBase");
				var derivedArg = table.CreateInstance("Tests.ArgDerived");
				results.Add("t-base:" + table.SendMessage(target, "TakeT", baseArg));
				results.Add("t-derived:" + table.SendMessage(target, "TakeT", derivedArg));
				results.Add("u-derived:" + table.SendMessage(target, "TakeU", derivedArg));
				results.Add("u-base:" + table.SendMessage(target, "TakeU", baseArg));
				results.Add("send-u:" + table.Send(target, "TakeU", derivedArg, out var called) + ":" + called);
			}),
			("Tests.DerivedNotNull", (table, results) =>
			{
				var target = table.CreateInstance("Tests.DerivedNotNull");
				results.Add("msg:" + table.SendMessage(target, "Take", "value"));
				results.Add("send:" + table.Send(target, "Take", "value", out var called) + ":" + called);
			}));
	}

	[Fact]
	public void MessageExpressionHandlesFlagCombinations()
	{
		var generatorType = typeof(FerriteLifecycleGenerator);
		var enumType = generatorType.GetNestedType("ScriptMessages", BindingFlags.NonPublic)!;
		var method = generatorType.GetMethod("MessageExpression", BindingFlags.NonPublic | BindingFlags.Static)!;
		var names = new[]
		{
			"Awake", "OnEnable", "Start", "StartRoutine", "FixedUpdate", "Update", "LateUpdate", "OnDisable",
			"OnDestroy", "OnApplicationQuit", "OnBeforeTransformParentChanged", "OnTransformParentChanged",
			"OnTransformChildrenChanged", "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit",
			"OnTriggerEnter", "OnTriggerStay", "OnTriggerExit", "OnJointBreak", "OnApplicationFocus",
			"OnBecameVisible", "OnBecameInvisible", "OnAnimatorMove"
		};
		const string prefix = "global::Ferrite.Lifecycle.ScriptMessages.";

		string Expression(uint value)
		{
			return (string)method.Invoke(null, new[] { Enum.ToObject(enumType, value) })!;
		}

		void AssertMask(uint mask)
		{
			var expected = mask == 0
				? new[] { prefix + "None" }
				: Enumerable.Range(0, names.Length).Where(i => (mask & (1u << i)) != 0).Select(i => prefix + names[i]).ToArray();
			var actual = Expression(mask).Split(new[] { " | " }, StringSplitOptions.None);
			Assert.Equal(expected, actual);
		}

		AssertMask(0);
		for (var i = 0; i < names.Length; i++)
		{
			AssertMask(1u << i);
		}

		for (var i = 0; i < names.Length; i++)
		{
			for (var j = i + 1; j < names.Length; j++)
			{
				AssertMask((1u << i) | (1u << j));
			}
		}

		for (uint mask = 0; mask < (1u << 12); mask++)
		{
			AssertMask(mask);
			AssertMask(mask << 12);
		}

		AssertMask((1u << names.Length) - 1);
		var random = new Random(12345);
		for (var i = 0; i < 256; i++)
		{
			AssertMask((uint)random.Next() & ((1u << names.Length) - 1));
		}
	}

	[Fact]
	public void EveryLifecycleFlagIsEmittedAndAllFlagsCompileTogether()
	{
		var definitions = new (string Name, string Body)[]
		{
			("Awake", "public void Awake() { }"),
			("OnEnable", "public void OnEnable() { }"),
			("Start", "public void Start() { }"),
			("StartRoutine", "public System.Collections.IEnumerator Start() { yield break; }"),
			("FixedUpdate", "public void FixedUpdate() { }"),
			("Update", "public void Update() { }"),
			("LateUpdate", "public void LateUpdate() { }"),
			("OnDisable", "public void OnDisable() { }"),
			("OnDestroy", "public void OnDestroy() { }"),
			("OnApplicationQuit", "public void OnApplicationQuit() { }"),
			("OnBeforeTransformParentChanged", "public void OnBeforeTransformParentChanged() { }"),
			("OnTransformParentChanged", "public void OnTransformParentChanged() { }"),
			("OnTransformChildrenChanged", "public void OnTransformChildrenChanged() { }"),
			("OnCollisionEnter", "public void OnCollisionEnter(Ferrite.Collision value) { }"),
			("OnCollisionStay", "public void OnCollisionStay(Ferrite.Collision value) { }"),
			("OnCollisionExit", "public void OnCollisionExit(Ferrite.Collision value) { }"),
			("OnTriggerEnter", "public void OnTriggerEnter(Ferrite.Collider value) { }"),
			("OnTriggerStay", "public void OnTriggerStay(Ferrite.Collider value) { }"),
			("OnTriggerExit", "public void OnTriggerExit(Ferrite.Collider value) { }"),
			("OnJointBreak", "public void OnJointBreak(float value) { }"),
			("OnApplicationFocus", "public void OnApplicationFocus(bool value) { }"),
			("OnBecameVisible", "public void OnBecameVisible() { }"),
			("OnBecameInvisible", "public void OnBecameInvisible() { }"),
			("OnAnimatorMove", "public void OnAnimatorMove() { }")
		};

		var source = new StringBuilder();
		source.AppendLine("using System.Collections;");
		source.AppendLine("using System.Collections.Generic;");
		source.AppendLine("using Ferrite;");
		source.AppendLine("using Ferrite.Lifecycle;");
		source.AppendLine("namespace Tests {");
		source.AppendLine("public static class Tracker { public static List<string> Log = new List<string>(); }");
		for (var i = 0; i < definitions.Length; i++)
		{
			source.Append("public class Flag_").Append(i).Append(" : MonoBehaviour { ").Append(definitions[i].Body).AppendLine(" }");
		}
		source.AppendLine("public class AllFlags : MonoBehaviour {");
		foreach (var definition in definitions)
		{
			if (definition.Name == "Start")
			{
				continue;
			}
			source.Append(definition.Body).AppendLine();
		}
		source.AppendLine("}");
		source.AppendLine("}");

		WithGenerated(source.ToString(), generated =>
		{
			for (var i = 0; i < definitions.Length; i++)
			{
				var table = generated.Table("Tests.Flag_" + i)!;
				var reflection = generated.Reflection("Tests.Flag_" + i);
				Assert.Equal(reflection.Messages, table.Messages);
				Assert.True((table.Messages & table.Flag(definitions[i].Name)) != 0, definitions[i].Name);
				if (definitions[i].Name != "StartRoutine")
				{
					Assert.Equal(table.Flag(definitions[i].Name), table.Messages);
				}
				else
				{
					Assert.Equal(table.Flag("Start") | table.Flag("StartRoutine"), table.Messages);
				}
			}

			var all = generated.Table("Tests.AllFlags")!;
			var allReflection = generated.Reflection("Tests.AllFlags");
			Assert.Equal(allReflection.Messages, all.Messages);
			Assert.Equal(0xFFFFFFu, all.Messages);
			return true;
		});
	}

	[Fact]
	public void GeneratedCompilationDiagnosticsAreClean()
	{
		var source = """
			#nullable enable
			using System.Collections;
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class Outer<T> where T : class, new()
				{
					public class Base<T, U> : MonoBehaviour
						where T : struct, System.IComparable<T>
						where U : class, IEnumerable<T>, new()
					{
						public void Awake() { }
						private void OnEnable() { }
						public void Inner(T value) { }
						public void OuterValue(U value) { }
						public void Many(T[] values) { }
					}
				}

				public class Derived : Outer<object>.Base<int, List<int>> { }

				public class PrivateBase : MonoBehaviour
				{
					private void Awake() { }
					private void Execute(int value) { }
					private void Execute(string value) { }
				}

				public class DerivedPrivate : PrivateBase
				{
					private void OnEnable() { }
					public void Target(params object[] values) { }
				}

				public class Flags : MonoBehaviour
				{
					public void OnApplicationFocus(bool focused) { }
					public void OnBecameVisible() { }
					public void OnBecameInvisible() { }
					public void OnAnimatorMove() { }
				}
			}
			""";

		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			"Diagnostics_" + Guid.NewGuid().ToString("N"),
			new[]
			{
				CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs"),
				CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs")
			},
			References,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Enable));

		var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

		Assert.DoesNotContain(generatorDiagnostics, x => x.Severity == DiagnosticSeverity.Error);
		Assert.Contains(generatorDiagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("generic MonoBehaviour", StringComparison.Ordinal));
		var generatedTree = outputCompilation.SyntaxTrees.Single(x => x.FilePath.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal));
		var generatedDiagnostics = generatedTree.GetDiagnostics().Where(x => x.Severity >= DiagnosticSeverity.Warning).ToList();
		Assert.Empty(generatedDiagnostics);
		var errors = outputCompilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.Empty(errors);
		Assert.Contains("#nullable disable", generatedTree.ToString());

		using var stream = new System.IO.MemoryStream();
		var emit = outputCompilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
	}

	[Fact]
	public void GeneratorIsSilentWithoutFerriteReferencesOrCandidates()
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var withoutFerrite = CSharpCompilation.Create(
			"NoFerrite_" + Guid.NewGuid().ToString("N"),
			new[] { CSharpSyntaxTree.ParseText("public class Plain { public void Update() { } }", parseOptions, "Test.cs") },
			References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(withoutFerrite, out var withoutFerriteOutput, out var withoutFerriteDiagnostics);
		Assert.Empty(withoutFerriteDiagnostics);
		Assert.Single(withoutFerriteOutput.SyntaxTrees);
		Assert.DoesNotContain(withoutFerriteOutput.SyntaxTrees, x => x.FilePath.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal));

		var noCandidates = CSharpCompilation.Create(
			"NoCandidates_" + Guid.NewGuid().ToString("N"),
			new[]
			{
				CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs"),
				CSharpSyntaxTree.ParseText("public class Plain { public void Update() { } }", parseOptions, "Test.cs")
			},
			References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		driver.RunGeneratorsAndUpdateCompilation(noCandidates, out var noCandidatesOutput, out var noCandidatesDiagnostics);
		Assert.Empty(noCandidatesDiagnostics);
		Assert.Equal(2, noCandidatesOutput.SyntaxTrees.Count());
		Assert.DoesNotContain(noCandidatesOutput.SyntaxTrees, x => x.FilePath.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal));
	}

	[Fact]
	public void ScriptTypeAttributesMatchReflection()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class RequiredA : MonoBehaviour { }
				public class RequiredB : MonoBehaviour { }
				public class RequiredC : MonoBehaviour { }
				public class BaseRequired : MonoBehaviour { }
				public class DerivedRequired : MonoBehaviour { }

				[DefaultExecutionOrder(25)]
				[DisallowMultipleComponent]
				[RequireComponent(typeof(RequiredA))]
				[RequireComponent(typeof(RequiredB), typeof(RequiredC))]
				public class AttributeHost : MonoBehaviour { }

				[RequireComponent(typeof(RequiredA), typeof(RequiredB), typeof(RequiredC))]
				public class ThreeRequiredHost : MonoBehaviour { }

				[DefaultExecutionOrder(10)]
				[DisallowMultipleComponent]
				[RequireComponent(typeof(BaseRequired))]
				public class AttributeBase : MonoBehaviour { }

				[RequireComponent(typeof(DerivedRequired))]
				public class AttributeDerived : AttributeBase { }

				public class InheritedAttributeDerived : AttributeBase { }

				[DefaultExecutionOrder(30)]
				public class OverrideOrderDerived : AttributeBase { }
			}
			""";

		AssertParityMany(
			source,
			("Tests.AttributeHost", (table, results) => { }),
			("Tests.ThreeRequiredHost", (table, results) => { }),
			("Tests.AttributeBase", (table, results) => { }),
			("Tests.AttributeDerived", (table, results) => { }),
			("Tests.InheritedAttributeDerived", (table, results) => { }),
			("Tests.OverrideOrderDerived", (table, results) => { }));
	}

	[Fact]
	public void InaccessibleSignaturesFallBackForWholeType()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class InaccessibleSignature : MonoBehaviour
				{
					private sealed class Hidden { }

					private Hidden CreateHidden() => new Hidden();
					public void Update() { Tracker.Log.Add("update"); }
				}

				public class NormalBehaviour : MonoBehaviour
				{
					public void Update() { Tracker.Log.Add("normal"); }
				}

				public class Container
				{
					private class HiddenRequired : MonoBehaviour { }

					[RequireComponent(typeof(HiddenRequired))]
					public class AttributeHost : MonoBehaviour
					{
						public void Update() { Tracker.Log.Add("attribute-host"); }
					}
				}
			}
			""";

		var (generated, generatedSource, _) = Build(source);
		Assert.DoesNotContain("InaccessibleSignature", generatedSource);
		Assert.DoesNotContain("Container.AttributeHost", generatedSource);
		Assert.Null(generated.Table("Tests.InaccessibleSignature"));
		Assert.Null(generated.Table("Tests.Container+AttributeHost"));
		Assert.NotNull(generated.Table("Tests.NormalBehaviour"));
		Assert.DoesNotContain(generated.GeneratorDiagnostics, x => x.Severity == DiagnosticSeverity.Error);
		Assert.Contains(generated.GeneratorDiagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("Tests.InaccessibleSignature", StringComparison.Ordinal));
		Assert.Contains(generated.GeneratorDiagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("RequireComponent", StringComparison.Ordinal));
	}

	[Fact]
	public void FileLocalKeywordAndObsoleteTypesCompile()
	{
		var source = """
			using System;
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				file class FileLocalBehaviour : MonoBehaviour
				{
					public void Update() { Tracker.Log.Add("file-local"); }
				}

				public class @class<T> : MonoBehaviour
				{
					public void Echo(T value) { Tracker.Log.Add("echo:" + value); }
				}

				public class KeywordDerived : @class<string>
				{
				}

				[Obsolete("old", true)]
				public class ObsoleteBehaviour : MonoBehaviour
				{
					public void Update() { Tracker.Log.Add("obsolete"); }
				}
			}
			""";

		var (generated, generatedSource, _) = Build(source);
		Assert.DoesNotContain("FileLocalBehaviour", generatedSource);
		Assert.DoesNotContain("ObsoleteBehaviour", generatedSource);
		Assert.Contains("global::Tests.@class", generatedSource);
		Assert.Contains("#pragma warning disable CS0612, CS0618, CS0619", generatedSource);
		Assert.NotNull(generated.Table("Tests.KeywordDerived"));
		Assert.Null(generated.Table("Tests.ObsoleteBehaviour"));
	}

	[Fact]
	public void DynamicAndNullableDispatchMatchReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class DynamicAndNullable : MonoBehaviour
				{
					public void EchoDynamic(dynamic value) { Tracker.Log.Add("dynamic"); }
					public void EchoNullable(int? value) { Tracker.Log.Add("nullable:" + value); }
					public void Overload(int? value) { Tracker.Log.Add("overload-nullable:" + value); }
					public void Overload(int value) { Tracker.Log.Add("overload-int:" + value); }
					public void ParamsDynamic(params dynamic[] values) { Tracker.Log.Add("params-dynamic:" + values.Length); }
					public void ParamsNullable(params int?[] values) { Tracker.Log.Add("params-nullable:" + values.Length + ":" + values[0]); }
				}
			}
			""";

		AssertParity(source, "Tests.DynamicAndNullable", (table, results) =>
		{
			var target = table.CreateInstance("Tests.DynamicAndNullable");
			results.Add("send-dynamic:" + table.Send(target, "EchoDynamic", 42, out var dynamicCalled) + ":" + dynamicCalled);
			results.Add("send-dynamic-null:" + table.Send(target, "EchoDynamic", null, out var dynamicNullCalled) + ":" + dynamicNullCalled);
			results.Add("message-dynamic:" + table.SendMessage(target, "EchoDynamic", "text"));
			results.Add("message-dynamic-null:" + table.SendMessage(target, "EchoDynamic", null));
			results.Add("send-nullable:" + table.Send(target, "EchoNullable", 7, out var nullableCalled) + ":" + nullableCalled);
			results.Add("send-nullable-null:" + table.Send(target, "EchoNullable", null, out var nullableNullCalled) + ":" + nullableNullCalled);
			results.Add("message-nullable:" + table.SendMessage(target, "EchoNullable", 8));
			results.Add("message-nullable-null:" + table.SendMessage(target, "EchoNullable", null));
			results.Add("message-overload-int:" + table.SendMessage(target, "Overload", 9));
			results.Add("message-overload-nullable:" + table.SendMessage(target, "Overload", (int?)10));
			results.Add("message-params-dynamic:" + table.SendMessage(target, "ParamsDynamic", 11));
			results.Add("message-params-nullable:" + table.SendMessage(target, "ParamsNullable", 12));
		});
	}

	[Fact]
	public void GeneratedSourceUsesVersionedCodeAttribute()
	{
		var source = """
			using Ferrite;

			namespace Tests
			{
				public class Versioned : MonoBehaviour { public void Update() { } }
			}
			""";

		var (_, generatedSource, _) = Build(source);
		const string attribute = "[global::System.CodeDom.Compiler.GeneratedCode(\"Carbon.FerriteLifecycle.Generator\", \"1.1.0\")]";
		Assert.Equal(2, generatedSource.Split(new[] { attribute }, StringSplitOptions.None).Length - 1);
	}

	[Fact]
	public void GeneratedSourceAndDiagnosticsAreDeterministic()
	{
		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class Zeta : MonoBehaviour { public void Update() { } }
				public class Alpha : MonoBehaviour { public void Awake() { } }
				public class Generic<T> : MonoBehaviour { }
				public class Middle : MonoBehaviour { public void Start() { } }
			}
			""";

		var (first, firstSource, _) = Build(source);
		var (second, secondSource, _) = Build(source);

		Assert.Equal(firstSource, secondSource);
		Assert.Equal(
			first.GeneratorDiagnostics.Select(x => x.Id + ":" + x.Location.SourceSpan),
			second.GeneratorDiagnostics.Select(x => x.Id + ":" + x.Location.SourceSpan));
		Assert.True(firstSource.IndexOf("class S_global__Tests_Alpha", StringComparison.Ordinal) < firstSource.IndexOf("class S_global__Tests_Middle", StringComparison.Ordinal));
		Assert.True(firstSource.IndexOf("class S_global__Tests_Middle", StringComparison.Ordinal) < firstSource.IndexOf("class S_global__Tests_Zeta", StringComparison.Ordinal));
	}

	[Fact]
	public void RecompilationAddsNewTablesAndKeepsFallback()
	{
		var first = """
			using Ferrite;

			namespace Tests
			{
				public class HostA : MonoBehaviour { public void Update() { } }
			}
			""";
		var second = """
			using Ferrite;

			namespace Tests
			{
				public class HostA : MonoBehaviour { public void Update() { } }
				public class HostB : MonoBehaviour { public void Start() { } }

				public class Broken : MonoBehaviour
				{
					private sealed class Hidden { }
					private void HiddenCall(Hidden value) { }
					public void UseHidden() { HiddenCall(new Hidden()); }
				}
			}
			""";

		var (before, _, _) = Build(first);
		Assert.NotNull(before.Table("Tests.HostA"));

		var (after, _, _) = Build(second);
		Assert.NotNull(after.Table("Tests.HostA"));
		Assert.NotNull(after.Table("Tests.HostB"));
		Assert.Null(after.Table("Tests.Broken"));
		Assert.Contains(after.GeneratorDiagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("Tests.Broken", StringComparison.Ordinal));
	}

	[Fact]
	public void LargeAssemblyUsesDictionaryLookup()
	{
		var types = string.Join(
			"\n",
			Enumerable.Range(0, 100).Select(i =>
				$"\t\t\t\tpublic class Host{i} : MonoBehaviour {{ public void Update() {{ Tracker.Log.Add(\"u{i}\"); }} }}"));
		var source = "using System.Collections.Generic;\n"
			+ "using Ferrite;\n"
			+ "using Ferrite.Lifecycle;\n"
			+ "namespace Tests\n"
			+ "{\n"
			+ "\tpublic static class Tracker { public static List<string> Log = new List<string>(); }\n"
			+ types + "\n"
			+ "}\n";

		var stopwatch = Stopwatch.StartNew();
		var (generated, generatedSource, _) = Build(source);
		stopwatch.Stop();

		Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(60), $"Generation took {stopwatch.Elapsed}");
		Assert.Contains("Tables.TryGetValue", generatedSource);
		Assert.NotNull(generated.Table("Tests.Host0"));
		Assert.NotNull(generated.Table("Tests.Host99"));
	}

	[Fact]
	public void ExternalAssemblyBasesAndPrivateMembersCompile()
	{
		var pluginName = "ExternalConsumer_" + Guid.NewGuid().ToString("N");
		var external = CompileReference($$"""
			using System.Runtime.CompilerServices;
			using Ferrite;

			[assembly: InternalsVisibleTo("{{pluginName}}")]

			namespace External
			{
				public class Base<T> : MonoBehaviour where T : class, new()
				{
					private void Awake() { }
					protected void OnEnable() { }
					public void Update() { }
					private void Echo(int value) { }
				}

				public class ClosedBase : Base<object>
				{
					public void Start() { }
				}

				internal class InternalBase : MonoBehaviour
				{
					internal void Awake() { }
					private void Update() { }
				}

				public class BrokenBase : MonoBehaviour
				{
					private sealed class Hidden { }
					private void HiddenCall(Hidden value) { }
					public void UseHidden() { HiddenCall(new Hidden()); }
					public void Update() { }
				}
			}
			""", "External_" + Guid.NewGuid().ToString("N"));

		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;
			using External;

			namespace Tests
			{
				public class Host : ClosedBase
				{
					private void LateUpdate() { }
					public void Echo(string value) { }
				}

				internal class InternalHost : InternalBase
				{
				}

				public class BrokenHost : BrokenBase
				{
					public void Start() { }
				}
			}
			""";

		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			pluginName,
			new[] { CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs") },
			References.Append(external),
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Disable,
				metadataImportOptions: MetadataImportOptions.All));

		var inputErrors = compilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(inputErrors.Count == 0, string.Join(Environment.NewLine, inputErrors));

		var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);
		Assert.DoesNotContain(generatorDiagnostics, x => x.Severity == DiagnosticSeverity.Error);

		var generatedSource = outputCompilation.SyntaxTrees.Single(x => x.FilePath.EndsWith("FerriteLifecycleTables.g.cs", StringComparison.Ordinal)).ToString();
		Assert.Contains("global::Tests.Host", generatedSource);
		Assert.Contains("global::Tests.InternalHost", generatedSource);
		Assert.DoesNotContain("global::Tests.BrokenHost", generatedSource);
		Assert.Contains(generatorDiagnostics, x => x.Id == "FER3002" && x.GetMessage().Contains("Tests.BrokenHost", StringComparison.Ordinal));

		var errors = outputCompilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));

		using var stream = new MemoryStream();
		var emit = outputCompilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
	}

	[Fact]
	public void GeneratedTablesCompileAgainstRealFerriteReferences()
	{
		var directory = Environment.GetEnvironmentVariable("FERRITE_REFS_DIR");
		if (string.IsNullOrWhiteSpace(directory) || Environment.Version.Major < 11)
		{
			return;
		}

		var enginePath = Path.Combine(directory, "Ferrite.Engine.dll");
		Assert.True(File.Exists(enginePath), "Ferrite.Engine.dll was not found in FERRITE_REFS_DIR");

		var source = """
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public class RequiredComponent : MonoBehaviour { }

				[DefaultExecutionOrder(15)]
				[DisallowMultipleComponent]
				[RequireComponent(typeof(RequiredComponent))]
				public class RealHost : MonoBehaviour
				{
					public void Awake() { }
					private void Update() { }
					protected void OnEnable() { }
					public void Echo(int value) { }
					public void Echo(string value) { }
				}
			}
			""";

		var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
		var references = References
			.Append(MetadataReference.CreateFromFile(enginePath))
			.Append(MetadataReference.CreateFromFile(Path.Combine(runtimeDirectory, "System.Runtime.dll")))
			.ToArray();
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			"RealFerrite_" + Guid.NewGuid().ToString("N"),
			new[] { CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs") },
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
		Assert.DoesNotContain(generatorDiagnostics, x => x.Severity == DiagnosticSeverity.Error);

		var errors = outputCompilation.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
		Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));

		using var stream = new MemoryStream();
		var emit = outputCompilation.Emit(stream);
		Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)));
	}

	[Fact]
	public void GeneratorHonorsCancellation()
	{
		var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			"Cancellation_" + Guid.NewGuid().ToString("N"),
			new[]
			{
				CSharpSyntaxTree.ParseText(Stubs, parseOptions, "Stubs.cs"),
				CSharpSyntaxTree.ParseText("using Ferrite; namespace Tests { public class Host : MonoBehaviour { } }", parseOptions, "Test.cs")
			},
			References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Disable));

		var driver = CSharpGeneratorDriver.Create(new IIncrementalGenerator[] { new FerriteLifecycleGenerator() });
		using var cancellation = new System.Threading.CancellationTokenSource();
		cancellation.Cancel();

		Assert.Throws<OperationCanceledException>(() =>
			driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _, cancellation.Token));
	}
}
