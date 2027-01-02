using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Carbon.Components;
using Carbon.Pooling;
using Carbon.Test;
using Network;
using Newtonsoft.Json;
using UnityEngine;

namespace Carbon.Plugins;

public partial class Tests
{
	public class CuiTests
	{
		private static readonly JsonSerializerSettings _settings = new()
		{
			DefaultValueHandling = DefaultValueHandling.Ignore,
			NullValueHandling = NullValueHandling.Ignore,
			FloatFormatHandling = FloatFormatHandling.Symbol
		};

		[Integrations.Test.Assert]
		public void every_member_is_written(Integrations.Test.Assert test)
		{
			var types = typeof(CuiElement).Assembly.GetTypes().ToList();
#if OXIDE_PUBLICIZED
			types.AddRange(typeof(Oxide.Game.Rust.Libraries.Covalence.RustPlayer).Assembly.GetTypes());
#endif
			types.RemoveAll(type => type.IsAbstract || !typeof(ICuiComponent).IsAssignableFrom(type) && !typeof(CuiElement).IsAssignableFrom(type));
			test.IsTrue(types.Count >= 23, $"{types.Count} types found");

			foreach (var type in types)
			{
				var error = Compare(Activator.CreateInstance(type), "nothing");

				foreach (var property in type.GetProperties().Where(x => x.CanWrite))
				{
					foreach (var value in Values(property.PropertyType))
					{
						var target = Activator.CreateInstance(type);
						property.SetValue(target, value);
						error ??= Compare(target, $"{property.Name} = {value}");
					}
				}

				test.IsTrue(error == null, error ?? $"{type.FullName} is the same");
			}
		}

		[Integrations.Test.Assert]
		public void plugin_classes_are_written(Integrations.Test.Assert test)
		{
			var elements = new List<CuiElement> { new CustomElement { Name = "first", Components = { new CustomComponent() } }, null };

			test.IsTrue(CuiHelper.ToJson(elements) == "[{\"extra\":2,\"name\":\"first\",\"components\":[{\"extra\":1,\"type\":\"Custom\"}]},null]", CuiHelper.ToJson(elements));
		}

		[Integrations.Test.Assert]
		public void ui_can_be_written_inside_other_ui(Integrations.Test.Assert test)
		{
			var inner = string.Empty;
			var component = new CustomComponent { Written = () => inner = CuiHelper.ToJson(new List<CuiElement> { new() { Name = "inner" } }) };
			var outer = CuiHelper.ToJson(new List<CuiElement> { new() { Name = "outer", Components = { component } } });

			test.IsTrue(inner == "[{\"name\":\"inner\",\"components\":[]}]", inner);
			test.IsTrue(outer == "[{\"name\":\"outer\",\"components\":[{\"extra\":1,\"type\":\"Custom\"}]}]", outer);
		}

		[Integrations.Test.Assert]
		public void panels_of_a_leaver_are_forgotten(Integrations.Test.Assert test)
		{
			var player = GameManager.server.CreateEntity("assets/prefabs/player/player.prefab", new Vector3(0, 1000, 0)) as BasePlayer;
			var elements = new List<CuiElement> { new() { Name = "panel" } };

			try
			{
				player.enableSaving = false;
				player.Spawn();
				player.net.OnConnected(new Connection { connected = true });

				CuiHelper.AddUi(player, elements);
				test.IsTrue(CuiHelper.ActivePanels[player].Contains("panel"), "panel is known");

				player.net.connection.connected = false;
				HookCaller.CallStaticHook(HookStringPool.GetOrAdd("OnPlayerDisconnected"), player, "test");
				CuiHelper.AddUi(player, elements);
				test.IsFalse(CuiHelper.ActivePanels.ContainsKey(player), "leaver is forgotten when a plugin sends UI in the same hook");
				player.net.OnDisconnected();
				CuiHelper.DestroyUi(player, "panel");
				CuiHelper.AddUi(player, elements);
				test.IsFalse(CuiHelper.ActivePanels.ContainsKey(player), "leaver is forgotten");
			}
			finally
			{
				CuiHelper.ActivePanels.Remove(player);
				player.Kill();
			}
		}

		private static string Compare(object target, string change)
		{
			var elements = new List<CuiElement> { target as CuiElement ?? new CuiElement { Name = "name", Components = { (ICuiComponent)target } } };
			var expected = new StringBuilder();
			JsonSerializer.Create(_settings).Serialize(new System.IO.StringWriter(expected), elements);
			expected.Replace("\\n", "\n");

			// Half a character pair can't be sent, clients get the replacement character
			var sent = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(expected.ToString()));
			if (CuiHelper.ToJson(elements) != sent) return $"{target.GetType().FullName} with {change} gives {CuiHelper.ToJson(elements)} instead of {sent}";

			return null;
		}

		private static IEnumerable<object> Values(Type type)
		{
			type = Nullable.GetUnderlyingType(type) ?? type;

			if (type == typeof(string)) return ["", "a \"b\" \\c\t\0", "line\nbreak", "line\nbreak \\n", "\\\\n\\", "\u00e9\u20ac\U0001F600", "\u041f\u0440 \u0085\u2028\r\n\u041f", "\ud800"];
			if (type == typeof(bool)) return [false, true];
			if (type == typeof(int)) return [0, 1, 10, int.MinValue, int.MaxValue];
			if (type == typeof(ulong)) return [0ul, 10ul, ulong.MaxValue];
			if (type == typeof(float)) return [0f, 1f, -0.25f, 0.1f, 1f / 3f, 1e7f, float.Epsilon, float.NaN, float.NegativeInfinity];
			if (type.IsEnum) return Enum.GetValues(type).Cast<object>().Append(Enum.ToObject(type, 77));
			if (type == typeof(CuiRectTransform)) return [new CuiRectTransform(), new CuiRectTransformComponent { AnchorMin = "0 0" }];
			if (type == typeof(CuiScrollbar)) return [new CuiScrollbar { Size = 5 }];

			throw new NotSupportedException($"No test values for {type}");
		}

		private class CustomElement : CuiElement
		{
			[JsonProperty("extra")]
			public int Extra { get; set; } = 2;
		}

		private class CustomComponent : ICuiComponent
		{
			[JsonProperty("extra")]
			public int Extra { get; set; } = 1;

			internal Action Written { get; set; }

			public string Type
			{
				get
				{
					Written?.Invoke();
					return "Custom";
				}
			}
		}
	}
}
