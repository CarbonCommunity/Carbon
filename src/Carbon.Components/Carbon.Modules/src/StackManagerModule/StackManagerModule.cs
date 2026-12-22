using System;
using System.Collections.Generic;
using System.Linq;
using Carbon.Base;
using Carbon.Extensions;
using UnityEngine;

/*
 *
 * Copyright (c) 2022 kasvoton, under the GNU v3 license rights
 * Copyright (c) 2022-2024 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Modules;
#pragma warning disable IDE0051

/// <summary>Changes how many of an item fit in one stack, for each category or item.</summary>
/// <remarks>The server is listed as modded while this is on. Turning it off restores the original stack sizes.</remarks>
public partial class StackManagerModule : CarbonModule<StackManagerConfig, StackManagerData>
{
	public override string Name => "StackManager";
	public override bool ForceModded => true;
	public override VersionNumber Version => new(1, 0, 0);
	public override Type Type => typeof(StackManagerModule);

	public override bool EnabledByDefault => false;

	public override void OnEnabled(bool initialized)
	{
		base.OnEnabled(initialized);

		if (!initialized || ItemManager.itemList == null) return;

		var hasChanged = false;

		foreach (var item in ItemManager.itemList.Where(item => !DataInstance.Items.ContainsKey(item.shortname)))
		{
			DataInstance.Items.Add(item.shortname, item.stackable);

			hasChanged = true;
		}

		if (hasChanged) Save();

		foreach (var category in ConfigInstance.Categories)
		{
			foreach (var item in ItemManager.itemList)
			{
				if (IsBypassed(item) || item.category != category.Key || ConfigInstance.Blacklist.Contains(item.shortname) || ConfigInstance.Items.ContainsKey(item.shortname)) continue;

				DataInstance.Items.TryGetValue(item.shortname, out var originalStack);

				if (originalStack > 0) item.stackable = Mathf.Clamp((int)(originalStack * category.Value * ConfigInstance.GlobalMultiplier), 1, int.MaxValue);
			}
		}

		foreach (var item in ItemManager.itemList)
		{
			if (IsBypassed(item) || !ConfigInstance.Items.ContainsKey(item.shortname)) continue;

			var value = ConfigInstance.Items[item.shortname];

			DataInstance.Items.TryGetValue(item.shortname, out var originalStack);

			if (originalStack > 0) item.stackable = Mathf.Clamp((int)(value * ConfigInstance.GlobalItemsMultiplier), 1, int.MaxValue);
		}
	}
	public override void OnDisabled(bool initialized)
	{
		base.OnDisabled(initialized);

		if (!initialized) return;

		Logger.Log("Rolling back item manager");

		foreach (var category in ConfigInstance.Categories)
		{
			foreach (var item in ItemManager.itemList)
			{
				if (item.category != category.Key || ConfigInstance.Blacklist.Contains(item.shortname) || ConfigInstance.Items.ContainsKey(item.shortname)) continue;

				DataInstance.Items.TryGetValue(item.shortname, out var originalStack);

				if (originalStack > 0) item.stackable = originalStack.Clamp(1, int.MaxValue);
			}
		}

		foreach (var item in ItemManager.itemList)
		{
			if (!ConfigInstance.Items.ContainsKey(item.shortname)) continue;

			DataInstance.Items.TryGetValue(item.shortname, out var originalStack);

			if (originalStack > 0) item.stackable = originalStack.Clamp(1, int.MaxValue);
		}
	}

	public bool IsBypassed(ItemDefinition definition)
	{
		if (definition.itemMods == null || definition.itemMods.Length == 0) return false;

		foreach (var mod in definition.itemMods)
		{
			if ((ConfigInstance.ProhibitItemContainerStacking && mod is ItemModContainer) ||
				(ConfigInstance.ProhibitItemConsumableContainerStacking && mod is ItemModConsumeContents) ||
				(ConfigInstance.ProhibitItemFishableStacking && mod is ItemModFishable) ||
				mod is ItemModPhoto)
			{
				return true;
			}
		}

		return false;
	}

	public override bool PreLoadShouldSave(bool newConfig, bool newData)
	{
		if (newConfig)
		{
			ConfigInstance.Blacklist.Add("water");
			ConfigInstance.Blacklist.Add("water.salt");
			ConfigInstance.Blacklist.Add("water.radioactive");
			return true;
		}

		return false;
	}
	public override void Load()
	{
		base.Load();

		OnEnableStatus();
	}

	public override void OnServerInit(bool initial)
	{
		base.OnServerInit(initial);

		if (!initial) return;

		OnEnabled(true);
	}
}

public class StackManagerConfig
{
	/// <summary>Multiplies the stack size of every category below. 2 is twice as many per stack.</summary>
	public float GlobalMultiplier = 1f;
	/// <summary>Multiplies the stack sizes set in Items.</summary>
	public float GlobalItemsMultiplier = 1f;
	/// <summary>Leaves items that hold other items at their original stack size.</summary>
	public bool ProhibitItemContainerStacking = false;
	/// <summary>Leaves items with contents you can drink or eat, like water bottles, at their original stack size.</summary>
	public bool ProhibitItemConsumableContainerStacking = true;
	/// <summary>Leaves fish at their original stack size.</summary>
	public bool ProhibitItemFishableStacking = false;

	/// <summary>Multiplier for each item category.</summary>
	public Dictionary<ItemCategory, float> Categories = new()
	{
		{ ItemCategory.Ammunition, 1 },
		{ ItemCategory.Attire, 1 },
		{ ItemCategory.Component, 1 },
		{ ItemCategory.Construction, 1 },
		{ ItemCategory.Electrical, 1 },
		{ ItemCategory.Food, 1 },
		{ ItemCategory.Fun, 1 },
		{ ItemCategory.Items, 1 },
		{ ItemCategory.Medical, 1 },
		{ ItemCategory.Misc, 1 },
		{ ItemCategory.Resources, 1 },
		{ ItemCategory.Tool, 1 },
		{ ItemCategory.Traps, 1 },
		{ ItemCategory.Weapon, 1 }
	};

	/// <summary>Exact stack size of single items, by item short name. Used instead of the category multiplier.</summary>
	public Dictionary<string, float> Items = new();
	/// <summary>Item short names the category multipliers skip. An entry in Items still counts.</summary>
	public HashSet<string> Blacklist = new();
}
public class StackManagerData
{
	/// <summary>Rust's original stack sizes, used to restore them.</summary>
	public Dictionary<string, int> Items = new();
}
