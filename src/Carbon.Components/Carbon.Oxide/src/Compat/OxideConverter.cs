using System.Collections.Immutable;
using Carbon.Compat.Patches;
using Carbon.Compat.Patches.Harmony;
using Carbon.Compat.Patches.Oxide;
using JetBrains.Annotations;

namespace Carbon.Compat.Converters;

/*
 *
 * Copyright (c) 2023-2024 Patrette, under the GNU v3 license rights
 * Copyright (c) 2023-2024 Carbon Community, under the GNU v3 license rights
 *
 */

[UsedImplicitly]
public class OxideConverter : BaseConverter
{
	public override ImmutableList<IAssemblyPatch> Patches => _patches;

	public override string Name => "Oxide";

	private readonly ImmutableList<IAssemblyPatch> _patches = new List<IAssemblyPatch>()
	{
        new OxideTypeRef(),
        new HarmonyTypeRef(),

        new OxideILSwitch(),
        new HarmonyILSwitch(),

        new HarmonyPatchProcessor(),

        new OxideEntrypoint(),

        new OxidePluginAttribute(),

        new ReflectionFlagsPatch(),
        new AssemblyVersionPatch(),

        new AssemblyDebugPatch()
	}.ToImmutableList();
}
