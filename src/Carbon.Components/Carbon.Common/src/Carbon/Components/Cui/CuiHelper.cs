using Facepunch;
using Network;
using Newtonsoft.Json;
using ProtoBuf;
using Formatting = Newtonsoft.Json.Formatting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Carbon.Components;

public sealed class JsonArrayPool<T> : IArrayPool<T>
{
	public static readonly JsonArrayPool<T> Shared = new();
	public T[] Rent(int minimumLength) => System.Buffers.ArrayPool<T>.Shared.Rent(minimumLength);
	public void Return(T[] array) => System.Buffers.ArrayPool<T>.Shared.Return(array);
}

public class JsonContext
{
	public readonly StringBuilder sb;
	public readonly StringWriter sw;
	public readonly JsonTextWriter jw;
	public readonly JsonTextWriter jwFormatted;

	public JsonContext()
	{
		sb = new StringBuilder(64 * 1024);
		sw = new StringWriter(sb, CultureInfo.InvariantCulture);
		jw = new JsonTextWriter(sw)
		{
			Formatting = Formatting.None,
			ArrayPool = JsonArrayPool<char>.Shared,
			CloseOutput = false
		};
		jwFormatted = new JsonTextWriter(sw)
		{
			Formatting = Formatting.Indented,
			ArrayPool = JsonArrayPool<char>.Shared,
			CloseOutput = false
		};
	}
}

/// <summary>
/// Sends and destroys CUI on clients, and (de)serializes element containers.
/// </summary>
public static class CuiHelper
{
	public static Dictionary<BasePlayer, HashSet<string>> ActivePanels { get; } = new();

	private static readonly JsonSerializerSettings _settings = new()
	{
		DefaultValueHandling = DefaultValueHandling.Ignore,
		NullValueHandling = NullValueHandling.Ignore,
		DateParseHandling = DateParseHandling.None,
		FloatFormatHandling = FloatFormatHandling.Symbol,
		StringEscapeHandling = StringEscapeHandling.Default
	};

	internal static readonly JsonSerializer Serializer = JsonSerializer.Create(_settings);
	private static readonly ThreadLocal<StringBuilder> _colorSb = new(() => new StringBuilder(32));

	public static HashSet<string> GetActivePanelList(BasePlayer player)
	{
		if (!ActivePanels.TryGetValue(player, out var panels))
		{
			ActivePanels[player] = panels = new();
		}

		return panels;
	}

	public static int DestroyActivePanelList(BasePlayer player, string[] except = null)
	{
		if (!ActivePanels.TryGetValue(player, out var panels))
		{
			return 0;
		}

		var temp = Pool.Get<List<string>>();
		temp.AddRange(panels);

		var count = 0;

		foreach (var element in temp.Where(x => except == null || except.Length == 0 || !except.Any(y => x.StartsWith(y))))
		{
			DestroyUi(player, element);
			count++;
		}

		Pool.FreeUnmanaged(ref temp);
		return count;
	}

	public static string ToJson(IReadOnlyList<CuiElement> elements, bool format = false)
	{
		return format ? Serialize(elements, Formatting.Indented) : CuiWriter.Write(elements).ToJson();
	}

	public static string ToJson(CuiElement element, bool format = false)
	{
		return JsonConvert.SerializeObject(element, format ? Formatting.Indented : Formatting.None, _settings).Replace("\\n", "\n");
	}

	internal static string Serialize(object value, Formatting formatting = Formatting.None)
	{
		using var text = new StringWriter(CultureInfo.InvariantCulture);
		Serializer.Serialize(new JsonTextWriter(text) { Formatting = formatting }, value);
		return text.ToString().Replace("\\n", "\n");
	}

	public static List<CuiElement> FromJson(string json) => JsonConvert.DeserializeObject<List<CuiElement>>(json);

	public static string GetGuid() => Guid.NewGuid().ToString("N");

	public static bool AddUi(BasePlayer player, string json)
	{
		if (player == null || player.net == null)
		{
			return false;
		}

		// CanUseUI
		if (HookCaller.CallStaticHook(1307002116, player, json) != null) return false;

		SendUi(player, CuiWriter.Write(json));
		return true;
	}

	public static bool AddUi(BasePlayer player, List<CuiElement> elements)
	{
		if (player == null || player.net == null)
		{
			return false;
		}

		string json = null;

		// CanUseUI
		if (HookSubscriberIndex.Get(1307002116).Length != 0 && HookCaller.CallStaticHook(1307002116, player, json = ToJson(elements)) != null) return false;

		var written = json == null ? CuiWriter.Write(elements) : CuiWriter.Write(json);

		if (player.Connection is { connected: true } && elements != null && elements.Count > 0)
		{
			var element = elements[0].Name;
			var panelList = GetActivePanelList(player);
			if (!panelList.Contains(element)) panelList.Add(element);
		}

		SendUi(player, written);
		return true;
	}

	private static void SendUi(BasePlayer player, CuiWriter written)
	{
		if (!Net.sv.IsConnected() || CommunityEntity.ServerInstance.net == null)
		{
			return;
		}

		var write = CommunityEntity.ServerInstance.ClientRPCStart("AddUI");
		written.CopyTo(write);
		CommunityEntity.ServerInstance.ClientRPCSend(write, new SendInfo(player.Connection));
	}

	public static bool DestroyUi(BasePlayer player, string name)
	{
		if (player?.net != null)
		{
			if (ActivePanels.TryGetValue(player, out var panels)) panels.Remove(name);

			// OnDestroyUI
			HookCaller.CallStaticHook(503981600, player, name);
			CommunityEntity.ServerInstance.ClientRPC(RpcTarget.Player("DestroyUI", player), name);
			return true;
		}

		return false;
	}

	public static bool DestroyUi(BasePlayer player, List<string> names)
	{
		if (player?.net == null || names == null || names.Count == 0)
		{
			return false;
		}

		for (var i = 0; i < names.Count; i++)
		{
			var name = names[i];
			if (ActivePanels.TryGetValue(player, out var panels)) panels.Remove(name);

			// OnDestroyUI
			HookCaller.CallStaticHook(503981600, player, name);
		}

		CommunityEntity.ServerInstance.SendDestroyUIs(player, names);
		return true;
	}

	public static bool DestroyUi(BasePlayer player, string[] names)
	{
		if (player?.net == null || names == null || names.Length == 0)
		{
			return false;
		}

		for (var i = 0; i < names.Length; i++)
		{
			var name = names[i];
			if (ActivePanels.TryGetValue(player, out var panels)) panels.Remove(name);

			// OnDestroyUI
			HookCaller.CallStaticHook(503981600, player, name);
		}

		CommunityEntity.ServerInstance.SendDestroyUIs(player, names);
		return true;
	}

	public static void SetColor(this ICuiColor elem, Color color)
	{
		var sb = _colorSb.Value;
		sb.Clear();
		sb.Append(color.r).Append(' ')
			.Append(color.g).Append(' ')
			.Append(color.b).Append(' ')
			.Append(color.a);
		elem.Color = sb.ToString();
	}

	public static Color GetColor(this ICuiColor elem) => ColorEx.Parse(elem.Color);
}

[JsonConverter(typeof(ComponentConverter))]
public interface ICuiComponent
{
	[JsonProperty("type")]
	string Type { get; }
}

public interface ICuiColor
{
	[JsonProperty("color")]
	string Color { get; set; }
}
