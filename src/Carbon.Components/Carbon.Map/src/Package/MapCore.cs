namespace Carbon.Components;

/// <summary>Patches and commands of what maps made for Carbon can do.</summary>
[Info("MapCore", "Carbon Community", "1.0.0")]
[Description("Maps made for Carbon: patches and commands.")]
public partial class MapCore : VanillaPlugin
{
	/// <summary>The one that's loaded, null before that.</summary>
	public static MapCore Current { get; internal set; }

	public override bool ManualCommands => true;
}
