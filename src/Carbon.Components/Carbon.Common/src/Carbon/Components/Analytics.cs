namespace Carbon.Components;

/// <summary>
/// Carbon-specific anonymously gathered analytics designed to help and inform us about Carbon features and their uses.
/// </summary>
public partial struct Analytics
{
	private Dictionary<string, object> _parameters;

	public static bool Enabled => Managers.Services.Analytics.Enabled;

	/// <summary>
	/// An empty metric to start from.
	/// </summary>
	public static readonly Analytics Singleton = default;

	/// <summary>
	/// Records a metric with an ID and its respective value. Numbers have to stay numbers, or they can't be summed up later.
	/// </summary>
	/// <param name="key">Metric ID.</param>
	/// <param name="value">Metric value.</param>
	public Analytics Include(string key, object value)
	{
		var metric = this;
		metric._parameters ??= new();
		metric._parameters[key] = value;
		return metric;
	}

	/// <summary>
	/// Sends the metric with everything it includes. Safe to call from any thread.
	/// </summary>
	/// <param name="eventName">Name of the event. Google only knows letters, digits and underscores.</param>
	public Analytics Submit(string eventName)
	{
		Managers.Services.Analytics.LogEvents(eventName, _parameters);
		return this;
	}
}
