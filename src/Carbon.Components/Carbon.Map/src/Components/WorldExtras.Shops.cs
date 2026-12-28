using Newtonsoft.Json;

namespace Carbon.Components;

/// <summary>What the vending machines of a map sell.</summary>
public static partial class WorldExtras
{
	private static readonly Dictionary<string, NPCVendingOrder> _orders = [];

	private static ShopData FindShop(string name)
	{
		foreach (var shop in Data?.Shops ?? [])
		{
			if (shop.Name == name)
			{
				return shop;
			}
		}

		return null;
	}

	private static void ApplyShop(BaseEntity entity, EntityData options)
	{
		if (entity is not NPCVendingMachine machine || string.IsNullOrEmpty(options.Shop) || FindShop(options.Shop) is not { } shop)
		{
			return;
		}

		if (!_orders.TryGetValue(shop.Name, out var orders))
		{
			_orders[shop.Name] = orders = ScriptableObject.CreateInstance<NPCVendingOrder>();
			orders.name = shop.Name;
			var hasSkins = (shop.Orders ?? []).Any(x => !string.IsNullOrEmpty(x.Skin) || !string.IsNullOrEmpty(x.CurrencySkin));
			orders.orders = (shop.Orders ?? []).Select(x => GetOrder(x, hasSkins)).Where(x => x != null).ToArray();
		}

		if (orders.orders.Length == 0)
		{
			return;
		}

		machine.alternativeVendingOrders = null;
		machine.vendingOrders = orders;
		machine.refillTimes = null;
		machine.BypassDynamicPricing = shop.FixedPrices;
		machine.shopName = shop.Name;
		machine.InstallFromVendingOrders();
		machine.UpdateMapMarker();
		machine.SendNetworkUpdate();
	}

	/// <param name="hasSkins">Whether any order of the shop has a skin.</param>
	private static NPCVendingOrder.Entry GetOrder(OrderData data, bool hasSkins)
	{
		if (ItemManager.FindItemDefinition(data.Item) is not { } item || ItemManager.FindItemDefinition(data.Currency) is not { } currency)
		{
			return null;
		}

		NPCVendingOrder.Entry order;

		if (hasSkins)
		{
			var skin = data.IsBlueprint ? 0 : GetSkin(data.Skin, ref item);
			order = new SkinnedOrder { SellSkin = skin, CurrencySkin = GetSkin(data.CurrencySkin, ref currency) };
		}
		else
		{
			order = new NPCVendingOrder.Entry();
		}

		order.sellItem = item;
		order.sellItemAmount = Mathf.Max(1, data.Amount);
		order.sellItemAsBP = data.IsBlueprint;
		order.currencyItem = currency;
		order.currencyAmount = Mathf.Max(1, data.Price);
		order.maxStock = Mathf.Max(1, data.Stock);
		order.refillAmount = Mathf.Max(1, data.Stock);
		order.refillDelay = Mathf.Max(1f, data.RefillMinutes * 60f);
		// Only matters with more orders than fit: then every start picks other ones.
		order.randomDetails = new NPCVendingOrder.EntryRandom { weight = 1f };
		return order;
	}

	/// <summary>Some skins are items of their own in Rust. Then that is the item, and it has no skin.</summary>
	private static ulong GetSkin(string text, ref ItemDefinition item)
	{
		ulong.TryParse(text, out var skin);
		ItemManager.TrySkinChangeItem(ref item, ref skin);
		return skin;
	}

	private static bool HasSkins(NPCVendingMachine machine)
	{
		return machine.vendingOrders != null && machine.vendingOrders.orders is { Length: > 0 } orders && orders[0] is SkinnedOrder;
	}

	/// <summary>Puts an order with skins on sale, which Rust itself would do without them. False when it's none of those.</summary>
	public static bool AddOrder(NPCVendingMachine machine, NPCVendingOrder.Entry entry)
	{
		if (entry is not SkinnedOrder order)
		{
			return false;
		}

		machine.AddSellOrder(order.sellItem.itemid, order.sellItemAmount, order.currencyItem.itemid, order.currencyAmount, machine.GetBPState(order.sellItemAsBP, false), order.SellSkin, order.CurrencySkin);
		AddStock(machine, order, order.maxStock * order.sellItemAmount);
		machine.RefreshSellOrderStockLevel();
		return true;
	}

	/// <summary>Fills up a shop with skins, for which Rust would count and make plain items. False when it has none.</summary>
	public static bool RefillShop(NPCVendingMachine machine)
	{
		if (machine.inventory == null || !HasSkins(machine))
		{
			return false;
		}

		var orders = machine.vendingOrders.orders;
		var now = Engine.Time.realtimeSinceStartup;
		machine.refillTimes ??= new float[orders.Length];

		for (var i = 0; i < orders.Length; i++)
		{
			if (now <= machine.refillTimes[i] || orders[i] is not SkinnedOrder order)
			{
				continue;
			}

			var amount = Mathf.Min(order.maxStock - GetStock(machine, order) / order.sellItemAmount, order.refillAmount) * order.sellItemAmount;

			if (amount > 0)
			{
				AddStock(machine, order, amount);
			}

			machine.refillTimes[i] = now + order.refillDelay;
		}

		return true;
	}

	/// <summary>Rust takes any skin for an order without one. In a shop that also sells skins, that would be those.</summary>
	public static void LeaveOutSkins(VendingMachine machine, ProtoBuf.VendingMachine.SellOrder order, List<Item> items)
	{
		if (order.sellSkinId == 0 && !order.itemToSellIsBP && machine is NPCVendingMachine npcMachine && HasSkins(npcMachine))
		{
			items.RemoveAll(static x => x.skin != 0);
		}
	}

	private static int GetStock(NPCVendingMachine machine, SkinnedOrder order)
	{
		if (order.sellItemAsBP)
		{
			return machine.inventory.GetAmount(BlueprintId, order.sellItem.itemid);
		}

		var amount = 0;

		foreach (var item in machine.inventory.itemList)
		{
			if (item.info == order.sellItem && item.skin == order.SellSkin)
			{
				amount += item.amount;
			}
		}

		return amount;
	}

	private static void AddStock(NPCVendingMachine machine, SkinnedOrder order, int amount)
	{
		var item = ItemManager.CreateByItemID(order.sellItemAsBP ? BlueprintId : order.sellItem.itemid, amount, order.SellSkin);

		if (item == null)
		{
			return;
		}

		if (order.sellItemAsBP)
		{
			item.blueprintTarget = order.sellItem.itemid;
		}

		machine.transactionActive = true;

		if (!item.MoveToContainer(machine.inventory))
		{
			item.Remove();
		}

		machine.transactionActive = false;
	}

	/// <summary>Rust's own orders have no room for skins. If one order of a shop has any, all of them are these.</summary>
	private class SkinnedOrder : NPCVendingOrder.Entry
	{
		public ulong SellSkin { get; set; }
		public ulong CurrencySkin { get; set; }
	}

	public class ShopData
	{
		[JsonProperty("name")] public string Name { get; set; }

		/// <summary>Whether prices stay the same, no matter how much is sold.</summary>
		[JsonProperty("fixedPrices")] public bool FixedPrices { get; set; }
		[JsonProperty("orders")] public OrderData[] Orders { get; set; }
	}

	public class OrderData
	{
		[JsonProperty("item")] public int Item { get; set; }
		[JsonProperty("amount")] public int Amount { get; set; }
		[JsonProperty("blueprint")] public bool IsBlueprint { get; set; }

		/// <summary>The skin it's sold with. Blueprints have none.</summary>
		[JsonProperty("skin")] public string Skin { get; set; }
		[JsonProperty("currency")] public int Currency { get; set; }

		/// <summary>When set, only items with this skin are taken as payment.</summary>
		[JsonProperty("currencySkin")] public string CurrencySkin { get; set; }
		[JsonProperty("price")] public int Price { get; set; }
		[JsonProperty("stock")] public int Stock { get; set; }
		[JsonProperty("refillMinutes")] public float RefillMinutes { get; set; }
	}
}
