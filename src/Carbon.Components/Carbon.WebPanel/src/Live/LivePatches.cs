using HarmonyLib;
using Group = Network.Visibility.Group;
using Harmony = HarmonyLib.Harmony;

namespace Carbon;

/// <summary>
/// Tells <see cref="LiveWorld"/> what the game sends to players. Only there while someone watches, so a server nobody looks at has none of this
/// in its way. Each of these changes a method of the game, which takes a moment, so that is spread over frames.
/// </summary>
internal static class LivePatches
{
	private static readonly Harmony harmony = new("com.carbon.webpanel.live");
	private static readonly (Type type, string method, string patch)[] all =
	[
		(typeof(BaseNetworkable), nameof(BaseNetworkable.OnNetworkGroupChange), nameof(ChangedCell)),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.TerminateOnClient), nameof(Ended)),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.SendNetworkUpdate_Position), nameof(Moved)),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.SendNetworkUpdate), nameof(Changed)),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.SendNetworkUpdateImmediate), nameof(Changed)),
		(typeof(BaseEntity), nameof(BaseEntity.SendNetworkUpdate_Flags), nameof(Changed)),
		(typeof(EffectNetwork), nameof(EffectNetwork.Send), nameof(Effected))
	];

	private static readonly MethodInfo[] patched = new MethodInfo[all.Length];
	private static int count;

	public static bool AreOn => count == all.Length;
	public static bool AreOff => count == 0;

	/// <summary>Puts one more in, if any is left.</summary>
	public static void AddNext()
	{
		if (AreOn)
		{
			return;
		}
		var (type, name, patch) = all[count];
		var method = AccessTools.Method(type, name);
		if (method == null)
		{
			Logger.Warn($"The live map of the Control Panel misses some of what happens: this version of Rust has no {type.Name}.{name}");
		}
		else
		{
			harmony.Patch(method, postfix: new HarmonyMethod(typeof(LivePatches), patch));
		}
		patched[count++] = method;
	}

	/// <summary>Takes one out again, if any is left.</summary>
	public static void RemoveNext()
	{
		if (AreOff)
		{
			return;
		}
		var method = patched[--count];
		patched[count] = null;
		if (method != null)
		{
			harmony.Unpatch(method, AccessTools.Method(typeof(LivePatches), all[count].patch));
		}
	}

	private static void ChangedCell(BaseNetworkable __instance, Group __0)
	{
		try
		{
			LiveWorld.OnCellChanged(__instance, __0);
		}
		catch (Exception ex)
		{
			LiveWorld.Fail(ex);
		}
	}

	private static void Ended(BaseNetworkable __instance, BaseNetworkable.DestroyMode __0)
	{
		try
		{
			LiveWorld.OnEnded(__instance, (byte)__0);
		}
		catch (Exception ex)
		{
			LiveWorld.Fail(ex);
		}
	}

	private static void Moved(BaseNetworkable __instance)
	{
		try
		{
			LiveWorld.OnChanged(__instance, isWhole: false);
		}
		catch (Exception ex)
		{
			LiveWorld.Fail(ex);
		}
	}

	private static void Changed(BaseNetworkable __instance)
	{
		try
		{
			LiveWorld.OnChanged(__instance, isWhole: true);
		}
		catch (Exception ex)
		{
			LiveWorld.Fail(ex);
		}
	}

	private static void Effected(Effect __0)
	{
		try
		{
			LiveWorld.OnEffect(__0);
		}
		catch (Exception ex)
		{
			LiveWorld.Fail(ex);
		}
	}
}
