#if !MINIMAL

using Carbon.Hooks;
using UnityEngine;

namespace Carbon.Hooks;

#pragma warning disable IDE0051

public partial class Category_Fixes
{
	public partial class Fixes_ItemCrafter
	{
		[HookAttribute.Patch("IOvenSmeltSpeedMultiplier", "IOvenSmeltSpeedMultiplier", typeof(BaseOven.BaseOvenWorkQueue), nameof(BaseOven.BaseOvenWorkQueue.RunJob), [typeof(BaseOven)])]
		[HookAttribute.Options(HookFlags.Hidden)]

		public class IOvenSmeltSpeedMultiplier : Patch
		{
			public static bool Prefix(BaseOven oven)
			{
				if (Community.Runtime.Core.IOvenSmeltSpeedMultiplier(oven) is not float speedMultiplier)
				{
					return true;
				}
				var interval = BaseOven.UpdateRate * Mathf.Max(speedMultiplier, 0.001f);
				if (oven.lastCookUpdate > interval)
				{
					// Slower ovens cook in batches, which costs them less wood
					var num = Mathf.Floor(oven.lastCookUpdate / Mathf.Min(interval, BaseOven.UpdateRate));
					oven.lastCookUpdate -= num * interval;
					// The game clears used up items once a second, so burned wood would give charcoal again
					ItemManager.DoRemoves();
					oven.Cook(BaseOven.UpdateRate * num);
				}
				if (oven.visualFood && oven.lastCookVisualsUpdate > BaseOven.VisualUpdateRate)
				{
					oven.lastCookVisualsUpdate = 0f;
					oven.CookVisuals();
				}

				return false;
			}
		}
	}
}

#endif
