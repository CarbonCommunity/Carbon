using Group = Network.Visibility.Group;

namespace Carbon;

internal sealed partial class LiveView
{
	public void Load(Group group)
	{
		waiting.Add(new Waiting(group, LiveWorld.DistanceTo(group, Place)));
	}

	/// <summary>The closest are at the end, which is where they get taken from.</summary>
	public void SortWaiting()
	{
		waiting.Sort(static (a, b) => b.Distance.CompareTo(a.Distance));
	}

	public void Leave(uint cell)
	{
		if (loading?.ID == cell)
		{
			loading = null;
		}
		for (int i = waiting.Count - 1; i >= 0; i--)
		{
			if (waiting[i].Group.ID == cell)
			{
				waiting.RemoveAt(i);
			}
		}
		output.Write((byte)LiveRecord.CellGone);
		output.Write(cell);
	}

	private void LoadAgain()
	{
		loading = null;
		waiting.Clear();
		foreach (var group in Cells.Values)
		{
			Load(group);
		}
		SortWaiting();
	}

	/// <summary>Sends what is in the cells they just got to see. Entities that come and go in between two frames are told of by the game.</summary>
	public void LoadCells(ref FrameBudget budget)
	{
		while (!budget.IsSpent && IsLoading && !IsBehind && Ahead + (uint)output.Length < LoadAhead)
		{
			if (loading == null)
			{
				loading = waiting[^1].Group;
				waiting.RemoveAt(waiting.Count - 1);
				loadingAt = int.MaxValue;
				output.Write((byte)LiveRecord.CellStart);
				output.Write(loading.ID);
			}
			// Backwards, because one that goes away gets replaced by the last one. That one was sent already.
			var things = loading.networkables;
			loadingAt = Math.Min(loadingAt, things?.Count ?? 0) - 1;
			if (loadingAt < 0)
			{
				output.Write((byte)LiveRecord.CellDone);
				output.Write(loading.ID);
				loading = null;
				continue;
			}
			if (things[loadingAt].handler is BaseEntity { IsDestroyed: false } entity)
			{
				LiveWorld.WriteEntity(entity, loading.ID, Bit);
			}
		}
	}
}
