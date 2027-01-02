using HarmonyLib;
using Rust.Ai.Gen2;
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
	/// <summary>
	/// With the types of the arguments where there is more than one with the name. They run after the method, or before it when that changes what
	/// has to be known.
	/// </summary>
	private static readonly (Type type, string method, string patch, Type[] arguments, bool isBefore)[] all =
	[
		(typeof(BaseNetworkable), nameof(BaseNetworkable.OnNetworkGroupChange), nameof(ChangedCell), null, false),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.TerminateOnClient), nameof(Ended), null, false),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.SendNetworkUpdate_Position), nameof(Moved), null, false),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.SendNetworkUpdate), nameof(Changed), null, false),
		(typeof(BaseNetworkable), nameof(BaseNetworkable.SendNetworkUpdateImmediate), nameof(Changed), null, false),
		(typeof(BaseEntity), nameof(BaseEntity.SendNetworkUpdate_Flags), nameof(Changed), null, false),
		(typeof(EffectNetwork), nameof(EffectNetwork.Send), nameof(Effected), [typeof(Effect), typeof(EntityNetworkRange)], false),
		(typeof(RootMotionPlayer), nameof(RootMotionPlayer.PlayServer), nameof(Acted), null, false),
		(typeof(RootMotionPlayer), nameof(RootMotionPlayer.StopServer), nameof(Interrupted), null, true),
		// Plugins that mute someone stop it before this.
		(typeof(BasePlayer), nameof(BasePlayer.OnReceivedVoice), nameof(Spoke), null, false)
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
		var (type, name, patch, arguments, isBefore) = all[count];
		MethodInfo method = null;
		try
		{
			method = AccessTools.Method(type, name, arguments) ?? throw new MissingMethodException(type.Name, name);
			var own = new HarmonyMethod(typeof(LivePatches), patch);
			harmony.Patch(method, prefix: isBefore ? own : null, postfix: isBefore ? null : own);
		}
		catch (Exception ex)
		{
			// The rest is still worth something.
			Logger.Error($"The live map of the Control Panel misses what {type.Name}.{name} would tell", ex);
			method = null;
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

	private static void Acted(RootMotionPlayer __instance, RootMotionPlayer.PlayServerState __0)
	{
		try
		{
			// It doesn't begin when there is no animation.
			if (__instance.currentPlayState == __0)
			{
				LiveWorld.OnActed(__instance.baseEntity, unchecked((uint)__0.GetAnimHash()));
			}
		}
		catch (Exception ex)
		{
			LiveWorld.Fail(ex);
		}
	}

	/// <summary>Before the method, which has it stopped. The game only tells players when it was still going on.</summary>
	private static void Interrupted(RootMotionPlayer __instance, RootMotionPlayer.PlayServerState __0, bool __1)
	{
		try
		{
			if (__1 && __0 is { isPlaying: true })
			{
				LiveWorld.OnActed(__instance.baseEntity, 0);
			}
		}
		catch (Exception ex)
		{
			LiveWorld.Fail(ex);
		}
	}

	private static void Spoke(BasePlayer __instance, ReadOnlySpan<byte> __0)
	{
		try
		{
			LiveWorld.OnVoice(__instance, __0);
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
