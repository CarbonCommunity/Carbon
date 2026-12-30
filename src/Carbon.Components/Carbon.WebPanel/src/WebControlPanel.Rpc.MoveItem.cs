namespace Carbon;

public static partial class WebControlPanel
{
	private enum ItemTarget
	{
		Container = 0,
		Drop = 10,
		Discard = 11
	}

	/// <summary>
	/// Moves an item, or only some of a stack, between everything a player carries and has open. Finds it by its ID, so it's never another one that got into its slot meanwhile.
	/// The answer is whether anything moved.
	/// </summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersInventory)]
	private static void RPC_MoveItem(BridgeRead read)
	{
		var player = BasePlayer.FindAwakeOrSleepingByID(read.UInt64());
		var item = FindItem(player, new ItemId(read.UInt64()));
		var target = (ItemTarget)read.Int32();
		var container = new ItemContainerId(read.UInt64());
		var position = Math.Max(read.Int32(), -1);
		var amount = read.Int32();

		var hasMoved = item != null && MoveItem(player, item, target, container, position, amount);
		if (hasMoved)
		{
			UpdateInventory(player);
		}
		var write = StartRpcResponse();
		write.WriteObject(hasMoved);
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Takes the ammo out of a weapon and gives it to the player. The answer is whether there was any.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersInventory)]
	private static void RPC_UnloadItem(BridgeRead read)
	{
		var player = BasePlayer.FindAwakeOrSleepingByID(read.UInt64());
		var item = FindItem(player, new ItemId(read.UInt64()));
		var magazine = (item?.GetHeldEntity() as BaseProjectile)?.primaryMagazine;
		var loaded = magazine?.contents ?? 0;
		if (loaded > 0)
		{
			item.ServerCommand("unload_ammo", player);
			UpdateInventory(player);
		}
		var write = StartRpcResponse();
		write.WriteObject(loaded > 0 && magazine.contents < loaded);
		SendRpcResponse(read.Connection, write);
	}

	private static Item FindItem(BasePlayer player, ItemId id)
	{
		return player.IsValid() ? player.inventory.FindItemByUID(id) : null;
	}

	/// <summary>Shows the player right away, instead of with the next round of updates.</summary>
	private static void UpdateInventory(BasePlayer player)
	{
		ItemManager.DoRemoves();
		player.inventory.ServerUpdate(0f);
	}

	private static bool MoveItem(BasePlayer player, Item item, ItemTarget target, ItemContainerId containerId, int position, int amount)
	{
		var isPart = amount > 0 && amount < item.amount;
		if (!isPart && player.GetActiveItem() == item)
		{
			player.UpdateActiveItem(default);
		}
		switch (target)
		{
			case ItemTarget.Drop:
				(isPart ? item.SplitItem(amount) : item).Drop(player.GetDropPosition(), player.GetDropVelocity());
				return true;
			case ItemTarget.Discard:
				(isPart ? item.SplitItem(amount) : item).Remove();
				return true;
			case ItemTarget.Container:
				var container = player.inventory.FindContainer(containerId);
				if (container == null)
				{
					return false;
				}
				if (container == player.inventory.containerWear && position >= 0)
				{
					position = player.inventory.GetConflictingWearSlot(item, position);
				}
				return isPart ? MovePart(player, item, container, position, amount) : MoveAll(player, item, container, position);
			default:
				return false;
		}
	}

	private static bool MoveAll(BasePlayer player, Item item, ItemContainer container, int position)
	{
		var amount = item.amount;
		var canSwap = !container.PlayerItemInputBlocked() && item.parent?.PlayerItemInputBlocked() != true;
		// It says no when only some of it fit onto another stack
		return item.MoveToContainer(container, position, sourcePlayer: player, allowSwap: canSwap) || item.amount != amount;
	}

	private static bool MovePart(BasePlayer player, Item item, ItemContainer container, int position, int amount)
	{
		// There is no swapping with what stays behind
		if (position >= 0 && container.GetSlot(position) is { } other && !other.CanStack(item))
		{
			return false;
		}
		var part = item.SplitItem(amount);
		if (part.MoveToContainer(container, position, sourcePlayer: player, allowSwap: false))
		{
			return true;
		}
		var hasMoved = part.amount != amount;
		item.amount += part.amount;
		part.MigrateItemOwnership(item, part.amount);
		part.Remove();
		item.MarkDirty();
		return hasMoved;
	}
}
