namespace Carbon.Plugins;

/// <summary>Carbon-only plugin base: hooks, commands and CUI, with no Oxide libraries.</summary>
public class VanillaPlugin : Plugin
{
	/// <summary>Registers chat and console commands.</summary>
	public CommandLibrary cmd;

	public override void Setup(string name, string author, VersionNumber version, string description)
	{
		base.Setup(name, author, version, description);

		cmd = CreateCommandLibrary();
	}

	public override void Dispose()
	{
		AccessControl.Current.Unregister(this);

		base.Dispose();
	}

	/// <summary>Override to use a custom command library.</summary>
	protected virtual CommandLibrary CreateCommandLibrary()
	{
		return new CommandLibrary();
	}
}
