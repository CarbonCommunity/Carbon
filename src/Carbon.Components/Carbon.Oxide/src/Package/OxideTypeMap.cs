namespace Oxide.Compatibility;

/// <summary>
/// Oxide type names that need help resolving: the CUI ones map to Carbon's own CUI types,
/// the ones Carbon has a same-named type for are pinned to the Oxide one.
/// </summary>
public static class OxideTypeMap
{
	private static readonly string[] CuiTypes =
	[
		"ComponentConverter", "CuiButtonComponent", "CuiElementContainer", "CuiImageComponent", "CuiInputFieldComponent",
		"CuiNeedsCursorComponent", "CuiNeedsKeyboardComponent", "CuiOutlineComponent", "CuiRawImageComponent",
		"CuiRectTransformComponent", "CuiRectTransform", "CuiCountdownComponent", "CuiCanvasGroupComponent",
		"CuiMaskComponent", "CuiTooltipComponent", "TimerFormat", "CuiTextComponent", "CuiScrollViewComponent",
		"CuiScrollbar", "CuiLayoutGroupComponent", "CuiHorizontalLayoutGroupComponent", "CuiVerticalLayoutGroupComponent",
		"CuiGridLayoutGroupComponent", "CuiContentSizeFitterComponent", "CuiLayoutElementComponent", "CuiDraggableComponent",
		"CuiSlotComponent", "CuiButton", "CuiElement", "ICuiGraphic", "ICuiEnableable", "CuiLabel", "CuiPanel",
		"CuiHelper", "ICuiComponent", "ICuiColor", "JsonContext"
	];

	/// <summary>Oxide full type name -> native full type name.</summary>
	public static IReadOnlyDictionary<string, string> Types { get; } = Build();

	private static Dictionary<string, string> Build()
	{
		var map = new Dictionary<string, string>
		{
			["Oxide.Core.VersionNumber"] = "Oxide.Core.VersionNumber",
			["Oxide.Core.Plugins.Plugin"] = "Oxide.Core.Plugins.Plugin",
			["Oxide.Core.Plugins.AutoPatchAttribute"] = "Oxide.Core.Plugins.AutoPatchAttribute"
		};

		foreach (var type in CuiTypes)
		{
			map[$"Oxide.Game.Rust.Cui.{type}"] = $"Carbon.Components.{type}";
		}

		return map;
	}

	/// <summary>
	/// Maps a full type name (nested types included, e.g. "Oxide.Core.Libraries.Timer.TimerInstance").
	/// Returns null when the type isn't renamed.
	/// </summary>
	public static string Map(string fullName)
	{
		if (string.IsNullOrEmpty(fullName))
		{
			return null;
		}

		if (Types.TryGetValue(fullName, out var mapped))
		{
			return mapped;
		}

		for (var index = fullName.LastIndexOf('.'); index > 0; index = fullName.LastIndexOf('.', index - 1))
		{
			if (Types.TryGetValue(fullName.Substring(0, index), out var parent))
			{
				return parent + fullName.Substring(index);
			}
		}

		return null;
	}

	/// <summary><see cref="Types"/> grouped by namespace, as short name to full name.</summary>
	public static IReadOnlyDictionary<string, Dictionary<string, string>> ByNamespace { get; } = Types
		.GroupBy(x => x.Key.Substring(0, x.Key.LastIndexOf('.')))
		.ToDictionary(x => x.Key, x => x.ToDictionary(y => y.Key.Substring(y.Key.LastIndexOf('.') + 1), y => y.Value));
}
