using System;
using System.Collections.Generic;
using System.Text;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	private static readonly string[] NumericConversionNames =
	[
		"ToChar", "ToSByte", "ToByte", "ToShort", "ToUShort", "ToInt",
		"ToUInt", "ToLong", "ToULong", "ToFloat", "ToDouble", "ToNullable"
	];

	[Fact]
	public static void ExhaustiveOrderedOverloadSubsetsMatchReflection()
	{
		AssertExhaustiveOrderedOverloads(
			"Numeric",
			[
				"public void Take(int value) { Tracker.Log.Add(\"int\"); }",
				"public void Take(int? value) { Tracker.Log.Add(\"nullable\"); }",
				"public void Take(long value) { Tracker.Log.Add(\"long\"); }",
				"public void Take(params object[] values) { Tracker.Log.Add(\"params\"); }"
			],
			(table, typeName, results) =>
			{
				var target = table.CreateInstance(typeName);
				foreach (var value in new object?[] { null, 5, 5L, 7.5, "x", new object[] { "a" } })
				{
					results.Add("send:" + table.Send(target, "Take", value, out var called) + ":" + called);
					results.Add("msg:" + table.SendMessage(target, "Take", value));
				}
			});

		AssertExhaustiveOrderedOverloads(
			"Interface",
			[
				"public void Take(string value) { Tracker.Log.Add(\"string\"); }",
				"public void Take(object value) { Tracker.Log.Add(\"object\"); }",
				"public void Take(IA value) { Tracker.Log.Add(\"IA\"); }",
				"public void Take(IB value) { Tracker.Log.Add(\"IB\"); }"
			],
			(table, typeName, results) =>
			{
				var target = table.CreateInstance(typeName);
				var both = table.CreateInstance("Tests.Both");
				foreach (var value in new object?[] { null, "x", new(), both })
				{
					results.Add("send:" + table.Send(target, "Take", value, out var called) + ":" + called);
					results.Add("msg:" + table.SendMessage(target, "Take", value));
				}
			});

		AssertExhaustiveOrderedOverloads(
			"Arity",
			[
				"public void Take() { Tracker.Log.Add(\"zero\"); }",
				"public void Take(int value) { Tracker.Log.Add(\"int\"); }",
				"public void Take(int left, int right) { Tracker.Log.Add(\"two\"); }",
				"public void Take(ref int value) { Tracker.Log.Add(\"ref\"); }"
			],
			(table, typeName, results) =>
			{
				var target = table.CreateInstance(typeName);
				foreach (var value in new object?[] { null, 5 })
				{
					results.Add("send:" + table.Send(target, "Take", value, out var called) + ":" + called);
					results.Add("msg:" + table.SendMessage(target, "Take", value));
				}
			});
	}

	[Fact]
	public static void ExhaustiveNumericConversionMatrixMatchesReflection()
	{
		var source = """
			using System.Collections.Generic;
			using Ferrite;
			using Ferrite.Lifecycle;

			namespace Tests
			{
				public static class Tracker { public static List<string> Log = new List<string>(); }

				public class NumericMatrix : MonoBehaviour
				{
					public void ToChar(char value) { Tracker.Log.Add("char"); }
					public void ToSByte(sbyte value) { Tracker.Log.Add("sbyte"); }
					public void ToByte(byte value) { Tracker.Log.Add("byte"); }
					public void ToShort(short value) { Tracker.Log.Add("short"); }
					public void ToUShort(ushort value) { Tracker.Log.Add("ushort"); }
					public void ToInt(int value) { Tracker.Log.Add("int"); }
					public void ToUInt(uint value) { Tracker.Log.Add("uint"); }
					public void ToLong(long value) { Tracker.Log.Add("long"); }
					public void ToULong(ulong value) { Tracker.Log.Add("ulong"); }
					public void ToFloat(float value) { Tracker.Log.Add("float"); }
					public void ToDouble(double value) { Tracker.Log.Add("double"); }
					public void ToNullable(int? value) { Tracker.Log.Add("nullable"); }
				}
			}
			""";

		AssertParity(source, "Tests.NumericMatrix", (table, results) =>
		{
			var target = table.CreateInstance("Tests.NumericMatrix");
			var names = NumericConversionNames;
			var values = new object?[]
			{
				(sbyte)-1, (byte)2, (short)-3, (ushort)4, 5, (uint)6,
				(long)-7, (ulong)8, 'A', 9.5f, 10.5, (int?)11, null
			};

			foreach (var value in values)
			{
				foreach (var name in names)
				{
					results.Add("send:" + name + ":" + table.Send(target, name, value, out var called) + ":" + called);
					results.Add("msg:" + name + ":" + table.SendMessage(target, name, value));
				}
			}
		});
	}

	private static void AssertExhaustiveOrderedOverloads(
		string poolName,
		string[] methods,
		Action<ScriptTable, string, List<string>> dispatch)
	{
		var sequences = OrderedSubsets(methods);
		var source = new StringBuilder();
		source.AppendLine("using System.Collections.Generic;");
		source.AppendLine("using Ferrite;");
		source.AppendLine("using Ferrite.Lifecycle;");
		source.AppendLine();
		source.AppendLine("namespace Tests");
		source.AppendLine("{");
		source.AppendLine("\tpublic static class Tracker { public static List<string> Log = new List<string>(); }");
		source.AppendLine("\tpublic interface IA { }");
		source.AppendLine("\tpublic interface IB { }");
		source.AppendLine("\tpublic class Both : IA, IB { }");
		source.AppendLine();

		var cases = new List<(string TypeName, Action<ScriptTable, List<string>> Scenario)>();
		for (var i = 0; i < sequences.Count; i++)
		{
			var typeName = "Tests.Ordered" + poolName + i;
			source.Append("\tpublic class Ordered").Append(poolName).Append(i).AppendLine(" : MonoBehaviour");
			source.AppendLine("\t{");
			foreach (var method in sequences[i])
			{
				source.Append("\t\t").AppendLine(method);
			}
			source.AppendLine("\t}");
			source.AppendLine();

			var capturedTypeName = typeName;
			cases.Add((typeName, (table, results) => dispatch(table, capturedTypeName, results)));
		}

		source.AppendLine("}");
		AssertParityMany(source.ToString(), [.. cases]);
	}

	private static List<string[]> OrderedSubsets(string[] methods)
	{
		var sequences = new List<string[]>();
		var count = methods.Length;
		for (var mask = 1; mask < (1 << count); mask++)
		{
			var selected = new List<string>();
			for (var i = 0; i < count; i++)
			{
				if ((mask & (1 << i)) != 0)
				{
					selected.Add(methods[i]);
				}
			}

			foreach (var permutation in Permutations([.. selected]))
			{
				sequences.Add(permutation);
			}
		}

		return sequences;
	}

	private static IEnumerable<string[]> Permutations(string[] values)
	{
		if (values.Length <= 1)
		{
			yield return values;
			yield break;
		}

		for (var i = 0; i < values.Length; i++)
		{
			var rest = new string[values.Length - 1];
			var index = 0;
			for (var j = 0; j < values.Length; j++)
			{
				if (j != i)
				{
					rest[index++] = values[j];
				}
			}

			foreach (var tail in Permutations(rest))
			{
				var result = new string[values.Length];
				result[0] = values[i];
				Array.Copy(tail, 0, result, 1, tail.Length);
				yield return result;
			}
		}
	}
}
