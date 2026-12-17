using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Oxide.Compatibility;

/// <summary>The "Permissions" section of carbon/config.json.</summary>
public class PermissionsConfig
{
	private const string Section = "Permissions";

	private static Config _source;
	private static PermissionsConfig _current;

	public string PlayerDefaultGroup = "default";
	public string AdminDefaultGroup = "admin";
	public string ModeratorDefaultGroup = "moderator";
	public bool AutoGrantPlayerGroup = true;
	public bool AutoGrantAdminGroup = true;
	public bool AutoGrantModeratorGroup = true;
	public Permission.SerializationMode PermissionSerialization = Permission.SerializationMode.Protobuf;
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
