using Facepunch;

namespace Carbon;

internal static partial class LiveWorld
{
	/// <summary>A panel says where its camera is, for the first time or again.</summary>
	public static void Look(BridgeConnection connection, Vector3 place, float radius, bool wantsVoices)
	{
		var settings = WebControlPanel.config.LiveMap;
		var view = Find(connection);
		if (view == null)
		{
			var most = Mathf.Clamp(settings.MaxViewers, 0, MaxViews);
			if (!settings.Enabled || failures >= MaxFailures || viewCount >= most)
			{
				Refuse(connection, !settings.Enabled ? LiveRefusal.TurnedOff : failures >= MaxFailures ? LiveRefusal.Broken : LiveRefusal.Full);
				return;
			}
			view = Pool.Get<LiveView>();
			view.Start(connection, Array.IndexOf(views, null));
			views[view.Number] = view;
			viewCount++;
			mainThread = Environment.CurrentManagedThreadId;
			Prepare();
		}
		view.HeardAt = Time.realtimeSinceStartup;
		view.Place = place;
		view.Radius = Mathf.Clamp(radius, MinRadius, Mathf.Max(settings.MaxRadius, MinRadius));
		if (view.WantsVoices != wantsVoices)
		{
			view.WantsVoices = wantsVoices;
			view.UpdateRights();
		}
	}

	public static void OnSeen(BridgeConnection connection, uint total)
	{
		Find(connection)?.OnSeen(total);
	}

	public static void Stop(BridgeConnection connection)
	{
		var view = Find(connection);
		if (view != null)
		{
			Remove(view);
		}
	}

	public static void StopAll()
	{
		foreach (var view in views)
		{
			if (view != null)
			{
				Remove(view);
			}
		}
	}

	/// <summary>For good, and at once.</summary>
	public static void Shutdown()
	{
		StopAll();
		while (!LivePatches.AreOff)
		{
			LivePatches.RemoveNext();
		}
	}

	/// <summary>The live map is an extra, so when it breaks it goes away instead of filling the log.</summary>
	public static void Fail(Exception ex)
	{
		failures++;
		Logger.Error("The live map of the Control Panel stopped", ex);
		StopAll();
	}

	private static LiveView Find(BridgeConnection connection)
	{
		foreach (var view in views)
		{
			if (view?.Connection == connection)
			{
				if (view.IsAlive)
				{
					return view;
				}
				Remove(view);
				return null;
			}
		}
		return null;
	}

	private static void Remove(LiveView view)
	{
		foreach (var id in view.Cells.Keys)
		{
			LeaveCell(id, view);
		}
		views[view.Number] = null;
		viewCount--;
		Pool.Free(ref view);
		if (viewCount > 0)
		{
			return;
		}
		changed.Clear();
		changes.Clear();
		departures.Clear();
		happenings.Clear();
		acts.Clear();
		spoken.Clear();
		voices.Length = 0;
		foreach (var walker in walkers.Values)
		{
			var gone = walker;
			Pool.Free(ref gone);
		}
		walkers.Clear();
		isTicking = false;
		patchedUntil = Time.realtimeSinceStartup + KeepPatchesFor;
	}

	private static void Refuse(BridgeConnection connection, LiveRefusal why)
	{
		var write = WebControlPanel.StartRpcResponse(MessageName);
		write.WriteObject(0u);
		write.WriteObject((byte)LiveRecord.Refused);
		write.WriteObject((byte)why);
		WebControlPanel.SendRpcResponse(connection, write);
	}
}
