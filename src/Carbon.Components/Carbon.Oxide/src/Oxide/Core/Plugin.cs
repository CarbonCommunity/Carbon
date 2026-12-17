using Newtonsoft.Json;

namespace Oxide.Core.Plugins;

/// <summary>Oxide plugin base: adds config, permissions, lang, timers, web requests and commands to a bare plugin.</summary>
[JsonObject(MemberSerialization.OptIn)]
public class Plugin : Carbon.Plugins.Plugin
{
	public Permission permission;
	public Command cmd;
	public Lang lang;
	public PluginTimers timer;
	public WebRequests webrequest;

	public bool HasConfig { get; set; }
	public bool HasMessages { get; set; }

	/// <summary>Oxide flavour of the plugin version.</summary>
	public new VersionNumber Version
	{
		get => (VersionNumber)base.Version;
		set => base.Version = value;
	}

	/// <summary>The JSON config of the plugin.</summary>
	public DynamicConfigFile Config { get; internal set; }

	/// <summary>Folder where <see cref="Config"/> lives.</summary>
	public virtual string ConfigFolder => Defines.GetConfigsFolder();

	public override void Setup(string name, string author, Carbon.VersionNumber version, string description)
	{
		base.Setup(name, author, version, description);

		permission = Interface.Oxide.Permission;
		cmd = new Command();
		lang = new Lang(this);
		timer = new PluginTimers(this);
		webrequest = new WebRequests();
	}

	public override void Dispose()
	{
		permission?.UnregisterPermissions(this);

		timer?.Clear();
		timer = null;

		base.Dispose();
	}

	#region Config

	public override void ILoadConfig()
	{
		try
		{
			LoadConfig();
		}
		catch (Exception ex)
		{
			LogError("Failed ILoadConfig", ex);
		}
	}

	protected virtual void LoadConfig()
	{
		Config = new DynamicConfigFile(Path.Combine(ConfigFolder, Name + ".json"));

		if (!Config.Exists(null))
		{
			CallHook(nameof(LoadDefaultConfig));
			SaveConfig();
		}
		try
		{
			if (Config.Exists(null)) Config.Load(null);
		}
		catch (Exception ex)
		{
			Logger.Error("Failed to load config file (is the config file corrupt?)", ex);
		}
	}
	protected virtual void LoadDefaultConfig()
	{
	}
	protected virtual void SaveConfig()
	{
		if (Config == null)
		{
			return;
		}
		try
		{
			if (Config.Count() > 0) Config.Save(null);
		}
		catch (Exception ex)
		{
			Logger.Error("Failed to save config file (does the config have illegal objects in it?) (" + ex.Message + ")", ex);
		}
	}

	private bool _loadedDefaultMessages;

	public override void ILoadDefaultMessages()
	{
		if (_loadedDefaultMessages)
		{
			return;
		}

		CallHook("LoadDefaultMessages");

		_loadedDefaultMessages = true;
	}

	protected virtual void LoadDefaultMessages()
	{
	}

	#endregion

	#region Covalence

	private void RegisterPermissions(IEnumerable<string> perms)
	{
		if (perms == null)
		{
			return;
		}

		foreach (var perm in perms)
		{
			if (!string.IsNullOrEmpty(perm) && !permission.PermissionExists(perm))
			{
				permission.RegisterPermission(perm, this);
			}
		}
	}

	public void AddCovalenceCommandSingle(string command, string callback, string perm)
	{
		AddCovalenceCommand([command], callback, perm);
	}

	public void AddCovalenceCommand(string command, string callback, params string[] perms)
	{
		cmd.AddCommand(command, this, callback, permissions: perms);
		RegisterPermissions(perms);
	}

	public void AddCovalenceCommand(string[] commands, string callback, string perm)
	{
		AddCovalenceCommand(commands, callback, string.IsNullOrEmpty(perm) ? [] : [perm]);
	}

	public void AddCovalenceCommand(string[] commands, string callback, params string[] perms)
	{
		foreach (var command in commands)
		{
			cmd.AddCommand(command, this, callback, permissions: perms);
		}

		RegisterPermissions(perms);
	}

	protected void AddUniversalCommand(string command, string callback, params string[] perms)
		=> AddCovalenceCommand(command, callback, perms);

	protected void AddUniversalCommand(string[] commands, string callback, params string[] perms)
		=> AddCovalenceCommand(commands, callback, perms);

	#endregion
}
