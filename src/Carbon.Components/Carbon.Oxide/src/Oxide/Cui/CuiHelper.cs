using Newtonsoft.Json;
using Native = Carbon.Components.CuiHelper;

namespace Oxide.Game.Rust.Cui;

/// <summary>Oxide's name for <see cref="Carbon.Components.CuiHelper"/>.</summary>
public static class CuiHelper
{
	public static Dictionary<BasePlayer, HashSet<string>> ActivePanels => Native.ActivePanels;

	public static HashSet<string> GetActivePanelList(BasePlayer player) => Native.GetActivePanelList(player);

	public static int DestroyActivePanelList(BasePlayer player, string[] except = null) => Native.DestroyActivePanelList(player, except);

	public static string ToJson(IReadOnlyList<Carbon.Components.CuiElement> elements, bool format = false) => Native.ToJson(elements, format);

	public static string ToJson(Carbon.Components.CuiElement element, bool format = false) => Native.ToJson(element, format);

	public static List<CuiElement> FromJson(string json) => JsonConvert.DeserializeObject<List<CuiElement>>(json);

	public static string GetGuid() => Native.GetGuid();

	public static bool AddUi(BasePlayer player, string json) => Native.AddUi(player, json);

	public static bool AddUi(BasePlayer player, List<Carbon.Components.CuiElement> elements) => Native.AddUi(player, elements);

	public static bool AddUi(BasePlayer player, List<CuiElement> elements) => Native.AddUi(player, elements?.ConvertAll<Carbon.Components.CuiElement>(x => x));

	public static bool DestroyUi(BasePlayer player, string name) => Native.DestroyUi(player, name);

	public static bool DestroyUi(BasePlayer player, List<string> names) => Native.DestroyUi(player, names);

	public static bool DestroyUi(BasePlayer player, string[] names) => Native.DestroyUi(player, names);

	public static void SetColor(this ICuiColor elem, Color color) => Native.SetColor(elem, color);

	public static Color GetColor(this ICuiColor elem) => Native.GetColor(elem);

	public static void SetColor<T>(this T elem, Color color) where T : Carbon.Components.ICuiColor => Native.SetColor(elem, color);

	public static Color GetColor<T>(this T elem) where T : Carbon.Components.ICuiColor => Native.GetColor(elem);
}
