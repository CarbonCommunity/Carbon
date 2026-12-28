using Facepunch;
using Network;
using Network.Visibility;
using Group = Network.Visibility.Group;

namespace Carbon;

internal static partial class LiveWorld
{
	/// <summary>Finds the cells around the cameras, for one of them in a frame.</summary>
	private static void LookAround(float now)
	{
		foreach (var view in views)
		{
			if (view == null || now < view.CellsUntil && (view.Place - view.CellsPlace).sqrMagnitude < LookAfter * LookAfter)
			{
				continue;
			}
			if (!view.IsAlive || now - view.HeardAt > ForgetAfter || !WebControlPanel.Account.HasPermission(view.Connection, WebControlPanel.PermissionTypes.MapEntities))
			{
				Remove(view);
				return;
			}
			view.MaySeePlayers = WebControlPanel.Account.HasPermission(view.Connection, WebControlPanel.PermissionTypes.PlayersView);
			view.CellsPlace = view.Place;
			view.CellsUntil = now + LookEvery;
			FindCells(view);
			return;
		}
	}

	private static void FindCells(LiveView view)
	{
		near.Clear();
		var visibility = Net.sv.visibility;
		var place = view.Place;
		AddGroup(visibility, EverywhereGroup);
		var layer = visibility.PositionToLayer(place.x, place.y, place.z, EntityNetworkRange.Large);
		switch (layer)
		{
			case LargeLayer:
				AddGroup(visibility, MainIslandGroup);
				AddCells(view, visibility, SmallLayer);
				AddCells(view, visibility, MediumLayer);
				AddCells(view, visibility, LargeLayer);
				AddCells(view, visibility, CaveLayer);
				break;
			case CaveLayer:
			case TunnelLayer:
				AddGroup(visibility, MainIslandGroup);
				AddCells(view, visibility, SmallLayer);
				AddCells(view, visibility, MediumLayer);
				AddCells(view, visibility, LargeLayer);
				AddCells(view, visibility, CaveLayer);
				AddCells(view, visibility, TunnelLayer);
				break;
			case DeepSeaLayer:
				AddGroup(visibility, DeepSeaGroup);
				AddCells(view, visibility, layer);
				break;
			default:
				AddCells(view, visibility, layer);
				break;
		}
		RoomNetworkGroups.GatherGroupsNear(place, Mathf.Min(view.Radius, RoomRadius), near);

		using var gone = Pool.Get<PooledList<uint>>();
		foreach (var known in view.Cells)
		{
			// One with the ID of an old one is a new one.
			if (!near.Contains(known.Value) || known.Value.networkables == null && known.Value.manager == null)
			{
				gone.Add(known.Key);
			}
		}
		for (int i = 0; i < gone.Count; i++)
		{
			view.Cells.Remove(gone[i]);
			LeaveCell(gone[i], view);
			view.Leave(gone[i]);
		}

		var hasNew = false;
		for (int i = 0; i < near.Count; i++)
		{
			var group = near[i];
			if (view.Cells.ContainsKey(group.ID) || DistanceTo(group, place) > GetRadius(view, group))
			{
				continue;
			}
			view.Cells[group.ID] = group;
			if (!cells.TryGetValue(group.ID, out var cell))
			{
				cells[group.ID] = cell = Pool.Get<Cell>();
			}
			cell.Group = group;
			cell.Views |= view.Bit;
			view.Load(group);
			hasNew = true;
		}
		if (hasNew)
		{
			view.SortWaiting();
		}
		near.Clear();
	}

	private static void LeaveCell(uint id, LiveView view)
	{
		if (cells.TryGetValue(id, out var cell) && (cell.Views &= ~view.Bit) == 0)
		{
			cells.Remove(id);
			Pool.Free(ref cell);
		}
	}

	private static void AddGroup(Manager visibility, uint id)
	{
		var group = visibility.TryGet(id);
		if (group != null)
		{
			near.TryAdd(group);
		}
	}

	/// <summary>With those that stay for now if they were there already.</summary>
	private static void AddCells(LiveView view, Manager visibility, int layer)
	{
		using var found = Pool.Get<FoundGroups>();
		var radius = GetRadius(view, layer) + Hold;
		// It only takes cells that are inside as a whole, and the largest are 64 m.
		var size = (radius + 64f) * 2f;
		visibility.AddGroups(layer, new Bounds(view.Place, new Vector3(size, size, size)), found.Groups, false);
		for (int i = 0; i < found.Groups.Count; i++)
		{
			if (DistanceTo(found.Groups[i], view.Place) <= radius)
			{
				near.TryAdd(found.Groups[i]);
			}
		}
	}

	private sealed class FoundGroups : Pool.IPooled, IDisposable
	{
		public readonly ListHashSet<Group> Groups = [];

		public void EnterPool()
		{
			Groups.Clear();
		}

		public void LeavePool()
		{
		}

		public void Dispose()
		{
			var self = this;
			Pool.Free(ref self);
		}
	}

	private static float GetRadius(LiveView view, Group group)
	{
		return IsCell(group) ? GetRadius(view, Net.sv.visibility.DeconstructGroupId((int)group.ID).layer) : float.MaxValue;
	}

	private static float GetRadius(LiveView view, int layer)
	{
		return layer switch
		{
			SmallLayer => Mathf.Min(view.Radius, SmallRadius),
			MediumLayer => Mathf.Min(view.Radius, MediumRadius),
			// They are out of sight from anywhere else.
			CaveLayer or TunnelLayer => Mathf.Min(view.Radius, SmallRadius),
			_ => view.Radius
		};
	}

	/// <summary>Not the inside of a room, and nothing that is for a whole part of the world.</summary>
	private static bool IsCell(Group group)
	{
		return !NetworkVisibilityGrid.IsRoomGroupId(group.ID) && !Net.sv.visibility.IsGroupIdSpecial(group.ID);
	}

	/// <summary>Along the ground. What is in rooms comes after what is around them, and what the whole world sees comes first.</summary>
	public static float DistanceTo(Group group, Vector3 place)
	{
		if (!IsCell(group))
		{
			return NetworkVisibilityGrid.IsRoomGroupId(group.ID) ? RoomRadius * 0.5f : 0f;
		}
		var min = group.bounds.min;
		var max = group.bounds.max;
		// With three at once, Max makes an array of them.
		var x = Mathf.Max(Mathf.Max(min.x - place.x, place.x - max.x), 0f);
		var z = Mathf.Max(Mathf.Max(min.z - place.z, place.z - max.z), 0f);
		return Mathf.Sqrt(x * x + z * z);
	}
}
