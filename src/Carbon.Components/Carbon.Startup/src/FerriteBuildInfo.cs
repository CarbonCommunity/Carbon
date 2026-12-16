#if FERRITE
using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Facepunch;
using Logger = Doorstop.Utility.Logger;

namespace Carbon.Startup.Core;

/// <summary>
/// Fills Rust's <see cref="BuildInfo"/> from bin/ferrite-game.json before the game starts. Ferrite looks for that file beside
/// Facepunch.Unity.dll, which Carbon's patched copy is loaded away from.
/// </summary>
internal static class FerriteBuildInfo
{
	private const string FileName = "ferrite-game.json";

	public static void Apply()
	{
		try
		{
			var file = Path.Combine(Defines.GetRustManagedFolder(), FileName);

			if (!File.Exists(file))
			{
				return;
			}

			using var document = JsonDocument.Parse(File.ReadAllText(file));
			var root = document.RootElement;

			if (!root.TryGetProperty("scm", out var scm) || scm.ValueKind != JsonValueKind.Object)
			{
				return;
			}

			var date = GetText(scm, "date");

			if (!TryGetTimestamp(date, out var timestamp))
			{
				TryGetTimestamp(GetText(root, "compiledUtc"), out timestamp);
			}

			BuildInfo._current = new BuildInfo
			{
				Date = timestamp,
				Scm = new BuildInfo.ScmInfo
				{
					Type = "Git",
					Branch = GetText(scm, "branch"),
					ChangeId = GetText(scm, "changeId"),
					Repo = "Facepunch/Rust",
					Date = GetText(scm, "localDate") is { Length: > 0 } localDate ? localDate : date
				},
				Build = new BuildInfo.BuildDesc
				{
					Node = GetText(root, "node")
				},
				Valid = true
			};
		}
		catch (Exception ex)
		{
			Logger.Error($" Couldn't read Rust's build info from '{FileName}'", ex);
		}
	}

	private static string GetText(JsonElement element, string name)
	{
		return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : string.Empty;
	}

	private static bool TryGetTimestamp(string value, out int timestamp)
	{
		var parsed = DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date);
		timestamp = parsed ? (int)date.ToUnixTimeSeconds() : 0;
		return parsed;
	}
}
#endif
