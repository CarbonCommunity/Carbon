namespace Oxide.Compatibility;

/// <summary>The server language, the lang folder and the translations of Carbon's own phrases.</summary>
public static class OxideLanguages
{
	private const string Section = "Language";

	private static readonly Dictionary<BaseHookable, Lang> _owners = new();

	/// <summary>Default language of the server, stored in carbon/config.json.</summary>
	public static string Server
	{
		get => Community.Runtime.Config.Extensions.TryGetValue(Section, out var language) && (string)language is { Length: > 0 } value ? value : "en";
		set
		{
			if (string.IsNullOrEmpty(value) || value == Server)
			{
				return;
			}

			Community.Runtime.Config.Extensions[Section] = value;
			Community.Runtime.SaveConfig();
		}
	}

	[Switch(Name = "-carbon.langdir", Help = "Overrides the lang directory of Carbon, aka the \"carbon/lang\" folder.")]
	public static string GetLangDir(string defaultValue = null) => CommandLineEx.GetArgumentResult("-carbon.langdir", defaultValue);

	/// <summary>Folder with the lang files, carbon/lang by default.</summary>
	public static string GetFolder()
	{
		var folder = Path.GetFullPath(GetLangDir(Path.Combine(Defines.GetRootFolder(), "lang")));
		Directory.CreateDirectory(folder);

		return folder;
	}

	/// <summary>Lang files of Carbon's core or one of its modules, created from the built-in phrases.</summary>
	public static Lang For(BaseHookable owner)
	{
		if (_owners.TryGetValue(owner, out var lang))
		{
			return lang;
		}

		_owners[owner] = lang = new Lang(owner);

		if (owner is CorePlugin)
		{
			lang.RegisterMessages(new(Localisation.Phrases), owner);
		}
		else if (owner is Carbon.Base.Interfaces.IModule module && module.GetDefaultPhrases() is { } phrases)
		{
			foreach (var language in phrases)
			{
				lang.RegisterMessages(language.Value, owner, language.Key);
			}
		}

		return lang;
	}

	internal static string Translate(BaseHookable owner, string key, string playerId)
	{
		return owner == null ? null : For(owner).GetMessage(key, owner, playerId);
	}
}
