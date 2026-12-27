using Newtonsoft.Json;

namespace Carbon;

public partial class Community
{
	protected virtual void InstallLibraries()
	{
		var previous = JsonConvert.DefaultSettings;
		JsonConvert.DefaultSettings = () =>
		{
			var settings = previous?.Invoke() ?? new JsonSerializerSettings();
			settings.Culture = CultureInfo.InvariantCulture;
			settings.ReferenceLoopHandling = ReferenceLoopHandling.Ignore;
			return settings;
		};

		Events.Trigger(CarbonEvent.LibrariesInstalled, EventArgs.Empty);
	}
}
