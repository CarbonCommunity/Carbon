using Facepunch;

namespace Carbon;

public static partial class WebControlPanel
{
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersInventory)]
	private static void RPC_SendPlayerInventory(BridgeRead read)
	{
		var player = BasePlayer.FindAwakeOrSleepingByID(read.UInt64());
		if (!player.IsValid())
		{
			return;
		}

		var inventory = player.inventory;
		var lootedEntity = inventory.loot.entitySource as StorageContainer;
		var write = StartRpcResponse();
		write.WriteObject(player.GetActiveItem()?.position ?? -1);
		WriteItems(write, inventory.containerMain);
		WriteItems(write, inventory.containerBelt);
		WriteItems(write, inventory.containerWear);
		write.WriteObject(lootedEntity != null);
		if (lootedEntity != null)
		{
			write.WriteObject(lootedEntity.panelName);
			WriteItems(write, lootedEntity.inventory);
		}

		// Panels from before this part stop reading above
		var backpack = FindContainer(3, player);
		write.WriteObject(backpack != null);
		if (backpack != null)
		{
			write.WriteObject(backpack.capacity);
			WriteItems(write, backpack);
		}
		WriteItemDetails(write, inventory.containerMain);
		WriteItemDetails(write, inventory.containerBelt);
		WriteItemDetails(write, inventory.containerWear);
		if (lootedEntity != null)
		{
			WriteItemDetails(write, lootedEntity.inventory);
			write.WriteObject(lootedEntity.net.ID.Value);
			write.WriteObject(lootedEntity.inventory.capacity);
		}
		if (backpack != null)
		{
			WriteItemDetails(write, backpack);
		}
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersInventory)]
	private static void RPC_MoveInventoryItem(BridgeRead read)
	{
		var player = BasePlayer.FindAwakeOrSleepingByID(read.UInt64());
		if (!player.IsValid())
		{
			return;
		}
		var fromContainer = FindContainer(read.Int32(), player);
		var fromPosition = read.Int32();
		var fromItem = fromContainer?.GetSlot(fromPosition);
		if (fromItem == null)
		{
			return;
		}
		var toContainerId = read.Int32();
		switch (toContainerId)
		{
			case 10: // Drop
				fromItem.Drop(player.GetDropPosition(), player.GetDropVelocity());
				break;
			case 11: // Discard
				fromItem.Remove();
				break;
			default:
				var toContainer = FindContainer(toContainerId, player);
				// A backpack can't go into itself
				if (toContainer == null || toContainer == fromItem.contents)
				{
					return;
				}
				fromItem.MoveToContainer(toContainer, Math.Max(read.Int32(), -1));
				break;
		}
	}

	/// <summary>What is in a box, a corpse or a dropped bag.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesView)]
	[WebCall.Condition.Permission(PermissionTypes.PlayersInventory)]
	private static void RPC_EntityContainers(BridgeRead read)
	{
		var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(read.UInt64())) as BaseEntity;
		if (!entity.IsValid())
		{
			return;
		}
		using var containers = Pool.Get<PooledList<ItemContainer>>();
		switch (entity)
		{
			case IItemContainerEntity { inventory: not null } storage:
				containers.Add(storage.inventory);
				break;
			case DroppedItemContainer { inventory: not null } dropped:
				containers.Add(dropped.inventory);
				break;
			case LootableCorpse { containers: not null } corpse:
				containers.AddRange(corpse.containers.Where(x => x != null));
				break;
		}

		var write = StartRpcResponse();
		write.WriteObject(containers.Count);
		for (int i = 0; i < containers.Count; i++)
		{
			write.WriteObject(containers[i].capacity);
			WriteItems(write, containers[i]);
			WriteItemDetails(write, containers[i]);
		}
		SendRpcResponse(read.Connection, write);
	}

	private static void WriteItems(BridgeWrite write, ItemContainer container)
	{
		write.WriteObject(container.itemList.Count);
		for (int i = 0; i < container.itemList.Count; i++)
		{
			new ItemInfo(container.itemList[i]).Serialize(write);
		}
	}

	/// <summary>One for each item <see cref="WriteItems"/> wrote, in the same order.</summary>
	private static void WriteItemDetails(BridgeWrite write, ItemContainer container)
	{
		for (int i = 0; i < container.itemList.Count; i++)
		{
			new ItemDetails(container.itemList[i]).Serialize(write);
		}
	}

	public struct ItemInfo(Item item)
	{
		private int itemId = item.info?.itemid ?? 0;
		private string shortName = item.info?.shortname ?? "";
		private int position = item.position;
		private int amount = item.amount;
		private float maxCondition = item.maxCondition;
		private float condition = item.condition;
		private float conditionNormalized = item.conditionNormalized;
		private bool hasCondition = item.hasCondition;

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(itemId);
			write.WriteObject(shortName);
			write.WriteObject(amount);
			write.WriteObject(position);
			write.WriteObject(maxCondition);
			write.WriteObject(condition);
			write.WriteObject(conditionNormalized);
			write.WriteObject(hasCondition);
		}
	}

	public struct ItemDetails(Item item)
	{
		private ulong uid = item.uid.Value;
		private ulong skin = item.skin;
		private string name = item.name ?? "";
		private string text = item.text ?? "";
		private string blueprint = item.IsBlueprint() ? item.blueprintTargetDef?.shortname ?? "" : "";
		private BaseProjectile.Magazine magazine = (item.GetHeldEntity() as BaseProjectile)?.primaryMagazine;
		private List<Item> contents = item.IsBackpack() ? null : item.contents?.itemList;
		private List<ItemOwnershipShare> ownership = item.ownershipShares;
		private ulong content = FindContent(item);

		/// <summary>The photo, painting or recording an item stands for, 0 for none.</summary>
		private static ulong FindContent(Item item)
		{
			var id = item.instanceData?.subEntity ?? default;
			return id.IsValid && BaseNetworkable.serverEntities.Find(id) is IUGCBrowserEntity content && HasContent(content) ? id.Value : 0;
		}

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(uid);
			write.WriteObject(skin);
			write.WriteObject(name);
			write.WriteObject(text);
			write.WriteObject(blueprint);
			write.WriteObject(magazine != null);
			if (magazine != null)
			{
				write.WriteObject(magazine.contents);
				write.WriteObject(magazine.capacity);
				write.WriteObject(magazine.ammoType?.shortname ?? "");
			}
			write.WriteObject(contents?.Count ?? 0);
			for (int i = 0; i < (contents?.Count ?? 0); i++)
			{
				new ItemInfo(contents[i]).Serialize(write);
			}
			write.WriteObject(ownership?.Count ?? 0);
			for (int i = 0; i < (ownership?.Count ?? 0); i++)
			{
				write.WriteObject(ownership[i].username ?? "");
				write.WriteObject(ownership[i].reason ?? "");
				write.WriteObject(ownership[i].amount);
			}
			write.WriteObject(content);
		}
	}
}
