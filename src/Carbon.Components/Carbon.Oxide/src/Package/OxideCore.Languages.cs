namespace Oxide.Compatibility;

#pragma warning disable IDE0051

public partial class OxideCore
{
	[CommandVar("lang", "Current server language for Carbon and plugins loaded.")]
	[AuthLevel(2)]
	private string ServerLang { get { return OxideLanguages.Server; } set { OxideLanguages.Server = value; } }

	[CommandVar("language", "Server language used by the Language API.")]
	[AuthLevel(2)]
	private string ServerLanguage { get { return OxideLanguages.Server; } set { OxideLanguages.Server = value; } }

#if WIN
	[ConsoleCommand("openlang", "Locally opens the language folder of Carbon.")]
	[AuthLevel(2)]
	private void OpenLang(ConsoleSystem.Arg arg)
	{
		var folder = OxideLanguages.GetFolder();
		Application.OpenURL(folder);
		arg.ReplyWith($"Opened '{folder}'");
	}
#endif
}
