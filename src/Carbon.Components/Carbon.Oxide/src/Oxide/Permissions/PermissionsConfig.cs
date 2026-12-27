using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Oxide.Compatibility;

/// <summary>The "Permissions" section of carbon/config.json.</summary>
public class PermissionsConfig
{
	private const string Section = "Permissions";

	private static Config _source;
	private static PermissionsConfig _current;

	/// <summary>Group for every player. Created if it doesn't exist.</summary>
	public string PlayerDefaultGroup = "default";
	/// <summary>Group for players with auth level 2 or 3. Created if it doesn't exist.</summary>
	public string AdminDefaultGroup = "admin";
	/// <summary>Group for players with auth level 1. Created if it doesn't exist.</summary>
	public string ModeratorDefaultGroup = "moderator";
	/// <summary>Adds every player to the player group when they join.</summary>
	public bool AutoGrantPlayerGroup = true;
	/// <summary>Adds players with auth level 2 to the admin group when they join, and removes others from it.</summary>
	public bool AutoGrantAdminGroup = true;
	/// <summary>Adds players with auth level 1 to the moderator group when they join, and removes others from it.</summary>
	public bool AutoGrantModeratorGroup = true;
	/// <summary>Where permissions are stored: 0 in data files, 1 in an SQL database, -1 nowhere. Switch with c.migrate_perms_sql and c.migrate_perms_proto to keep your permissions.</summary>
	public Permission.SerializationMode PermissionSerialization = Permission.SerializationMode.Protobuf;
	/// <summary>Loads all users from the SQL database when the server starts. Off loads each one when needed.</summary>
	public bool SqlPermissionUserPreload = true;

	/// <summary>The loaded section, read again whenever Carbon reloads its config.</summary>
	public static PermissionsConfig Current
	{
		get
		{
			var config = Community.Runtime.Config;

			if (_current == null || !ReferenceEquals(_source, config))
			{
				_source = config;
				_current = Read(config);
			}

			return _current;
		}
	}

	private static PermissionsConfig Read(Config config)
	{
		PermissionsConfig result = null;

		if (config.Extensions.TryGetValue(Section, out var section))
		{
			try
			{
				result = section.ToObject<PermissionsConfig>();
			}
			catch (Exception ex)
			{
				Logger.Error($"Invalid '{Section}' section in the Carbon config, using the defaults", ex);
			}
		}

		result ??= new();
		if (string.IsNullOrEmpty(result.PlayerDefaultGroup)) result.PlayerDefaultGroup = "default";
		if (string.IsNullOrEmpty(result.AdminDefaultGroup)) result.AdminDefaultGroup = "admin";
		if (string.IsNullOrEmpty(result.ModeratorDefaultGroup)) result.ModeratorDefaultGroup = "moderator";
		return result;
	}

	/// <summary>Writes the section to the Carbon config.</summary>
	public static void Save()
	{
		var current = Current;
		Community.Runtime.Config.Extensions[Section] = JObject.FromObject(current);
		Community.Runtime.SaveConfig();
	}

	/// <summary>Adds the section to the config when it isn't there yet.</summary>
	public static void EnsureSaved()
	{
		if (!Community.Runtime.Config.Extensions.ContainsKey(Section))
		{
			Save();
		}
	}
}
