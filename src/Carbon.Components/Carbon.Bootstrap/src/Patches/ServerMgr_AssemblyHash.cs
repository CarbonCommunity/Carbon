#if FERRITE
using System.Collections.Generic;
using System.Reflection;
using Ferrite.Mods;
using HarmonyLib;

namespace Patches;

/// <summary>
/// Hashes Rust's original Assembly-CSharp.dll instead of Carbon's patched copy, as the assembly location patch does on Unity.
/// </summary>
[HarmonyPatch(typeof(ServerMgr), nameof(ServerMgr.AssemblyHash), MethodType.Getter)]
internal static class ServerMgr_AssemblyHash
{
	public static string GetOriginalLocation(Assembly assembly)
	{
		return PatchedAssemblies.OriginalFile(assembly) ?? assembly.Location;
	}

	public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
	{
		return instructions.MethodReplacer(
			AccessTools.PropertyGetter(typeof(Assembly), nameof(Assembly.Location)),
			AccessTools.Method(typeof(ServerMgr_AssemblyHash), nameof(GetOriginalLocation)));
	}
}
#endif
