namespace Carbon;

/// <summary>What people know from playing. The panel has a name in every language for each of the keys.</summary>
internal static partial class EntityValues
{
	private const int MostSlots = 1000;
	private const int LongestText = 200;

	private static readonly Value[] usual =
	[
		new Usual<BaseCombatEntity>("health", Kind.Number, x => Show(x.Health()), (x, text) => x.SetHealth(Math.Max(ParseNumber(text), 1f))),
		new Usual<BaseCombatEntity>("maxHealth", Kind.Number, x => Show(x.MaxHealth()), SetMaxHealth),
		OfMetabolism("food", x => x.calories),
		OfMetabolism("water", x => x.hydration),
		OfMetabolism("radiation", x => x.radiation_poison),
		OfMetabolism("bleeding", x => x.bleeding),
		OfMetabolism("temperature", x => x.temperature),
		new Usual<BasePlayer>("name", Kind.Text, x => x.displayName, SetName, x => !IsReal(x)),
		new Usual<BuildingBlock>("grade", Kind.Choice, x => x.grade.ToString(), SetGrade, x => x.blockDefinition != null, GradesOf),
		new Usual<BaseEntity>("grounded", Kind.Toggle, x => Show(EntitySupport.IsUp(x)), (x, text) => EntitySupport.Set(x, ParseToggle(text)), EntitySupport.NeedsSupport),
		new Usual<BaseEntity>("code", Kind.Text, x => CodeLockOf(x).code, (x, text) => SetCode(x, text, isGuest: false), x => CodeLockOf(x) != null),
		new Usual<BaseEntity>("guestCode", Kind.Text, x => CodeLockOf(x).guestCode, (x, text) => SetCode(x, text, isGuest: true), x => CodeLockOf(x) != null),
		new Usual<StorageContainer>("slots", Kind.Whole, x => x.inventory.capacity.ToString(CultureInfo.InvariantCulture), SetSlots, x => x.inventory != null),
		new Usual<WorldItem>("amount", Kind.Whole, x => x.item.amount.ToString(CultureInfo.InvariantCulture), SetAmount, x => x.item != null),
		new Usual<BaseEntity>("fuel", Kind.Whole, x => FuelOf(x).GetFuelAmount().ToString(CultureInfo.InvariantCulture), SetFuel, x => FuelOf(x)?.HasValidInstance(true) == true),
		new Usual<VendingMachine>("shopName", Kind.Text, x => x.shopName, SetShopName),
		new Usual<SleepingBag>("bagName", Kind.Text, x => x.niceName, SetBagName),
		new Usual<SleepingBag>("bagOwner", Kind.Id, x => x.deployerUserID.ToString(CultureInfo.InvariantCulture), (x, text) => x.AssignToUser(ParseId(text))),
		new Usual<BaseEntity>("owner", Kind.Id, x => x.OwnerID.ToString(CultureInfo.InvariantCulture), SetOwner, x => x is not BasePlayer),
		new Usual<BaseEntity>("skin", Kind.Id, x => SkinOf(x).ToString(CultureInfo.InvariantCulture), SetSkin, x => x is not BasePlayer),
		new Usual<BaseEntity>("saved", Kind.Toggle, x => Show(x.enableSaving), (x, text) => x.EnableSaving(ParseToggle(text)), x => !IsReal(x))
	];

	private sealed class Usual<T>(string key, Kind kind, Func<T, string> read, Action<T, string> write, Func<T, bool> isThere = null, Func<T, string[]> choices = null)
		: Value(key, Part.Usual, kind) where T : BaseEntity
	{
		public override bool IsIn(BaseEntity entity)
		{
			return entity is T own && (isThere == null || isThere(own));
		}

		public override string Read(BaseEntity entity)
		{
			return read((T)entity) ?? string.Empty;
		}

		public override void Write(BaseEntity entity, string text)
		{
			write((T)entity, text);
		}

		public override string[] ChoicesOf(BaseEntity entity)
		{
			return choices?.Invoke((T)entity) ?? [];
		}
	}

	private static Usual<BasePlayer> OfMetabolism(string key, Func<PlayerMetabolism, MetabolismAttribute> of)
	{
		return new(key, Kind.Number, x => Show(of(x.metabolism).value), (x, text) =>
		{
			var attribute = of(x.metabolism);
			attribute.value = Mathf.Clamp(ParseNumber(text), attribute.min, attribute.max);
			x.metabolism.SendChanges();
			x.SendNetworkUpdate();
		}, x => x.metabolism != null && IsReal(x));
	}

	/// <summary>Someone who plays, and not a character of the server.</summary>
	private static bool IsReal(BaseEntity entity)
	{
		return entity is BasePlayer { IsNpc: false } player && player.userID.IsSteamId();
	}

	private static void SetMaxHealth(BaseCombatEntity entity, string text)
	{
		var most = Math.Max(ParseNumber(text), 1f);
		// Blocks go by their material, unless told otherwise.
		if (entity is BuildingBlock)
		{
			entity.OverrideMaxHealth(most);
			return;
		}
		entity.SetMaxHealth(most);
	}

	private static void SetName(BasePlayer player, string text)
	{
		player.displayName = Shorten(text);
		player.SendNetworkUpdate();
	}

	private static string[] GradesOf(BuildingBlock block)
	{
		return [.. block.blockDefinition.grades.Select(x => x.gradeBase.type).Where(x => x is > BuildingGrade.Enum.None and < BuildingGrade.Enum.Count).Distinct().OrderBy(x => x).Select(x => x.ToString())];
	}

	private static void SetGrade(BuildingBlock block, string text)
	{
		if (!GradesOf(block).Contains(text) || !Enum.TryParse<BuildingGrade.Enum>(text, out var grade))
		{
			throw new FormatException("This block can't be made of that.");
		}
		// The skins of one material don't fit on another.
		block.ChangeGradeAndSkin(grade, block.grade == grade ? block.skinID : 0);
	}

	/// <summary>The code lock on it, or itself.</summary>
	private static CodeLock CodeLockOf(BaseEntity entity)
	{
		return entity as CodeLock ?? entity.GetLock() as CodeLock;
	}

	private static void SetCode(BaseEntity entity, string text, bool isGuest)
	{
		if (text.Length > 0 && (text.Length != 4 || !text.All(x => x is >= '0' and <= '9')))
		{
			throw new FormatException("A code has 4 digits.");
		}
		var codeLock = CodeLockOf(entity);
		if (isGuest)
		{
			codeLock.guestCode = text;
			codeLock.hasGuestCode = text.Length > 0;
			codeLock.guestPlayers.Clear();
		}
		else
		{
			codeLock.code = text;
			codeLock.hasCode = text.Length > 0;
			codeLock.whitelistPlayers.Clear();
			if (text.Length == 0)
			{
				using var flags = codeLock.StartSetFlags(BaseEntity.FlagsUpdateMode.Local);
				flags.Set(BaseEntity.Flags.Locked, false);
			}
		}
		codeLock.SendNetworkUpdate();
	}

	private static void SetSlots(StorageContainer container, string text)
	{
		var slots = ParseWhole(text);
		if (slots is < 1 or > MostSlots)
		{
			throw new FormatException($"It can have 1 to {MostSlots} slots.");
		}
		// What is in the last ones would be somewhere nobody gets to.
		var last = container.inventory.itemList.Count == 0 ? -1 : container.inventory.itemList.Max(x => x.position);
		if (slots <= last)
		{
			throw new FormatException("There are items in the slots that would go away.");
		}
		container.inventory.capacity = (int)slots;
		container.inventory.MarkDirty();
		container.SendNetworkUpdate();
	}

	private static void SetAmount(WorldItem entity, string text)
	{
		entity.item.amount = checked((int)Math.Max(ParseWhole(text), 1));
		entity.item.MarkDirty();
		entity.SendNetworkUpdate();
	}

	private static IFuelSystem FuelOf(BaseEntity entity)
	{
		return entity switch
		{
			BaseVehicle vehicle => vehicle.GetFuelSystem(),
			HotAirBalloon balloon => balloon.GetFuelSystem(),
			_ => null
		};
	}

	private static void SetFuel(BaseEntity entity, string text)
	{
		var system = FuelOf(entity);
		var more = checked((int)Math.Max(ParseWhole(text), 0)) - system.GetFuelAmount();
		if (more > 0)
		{
			system.AddFuel(more);
		}
		else if (more < 0)
		{
			system.RemoveFuel(-more);
		}
	}

	private static void SetShopName(VendingMachine machine, string text)
	{
		machine.shopName = Shorten(text);
		machine.UpdateMapMarker();
		machine.SendNetworkUpdate();
	}

	private static void SetBagName(SleepingBag bag, string text)
	{
		bag.niceName = Shorten(text);
		bag.SendNetworkUpdate();
	}

	private static void SetOwner(BaseEntity entity, string text)
	{
		entity.OwnerID = ParseId(text);
		entity.SendNetworkUpdate();
	}

	/// <summary>Players see a dropped item with the skin of the item, whatever the entity around it says.</summary>
	public static ulong SkinOf(BaseEntity entity)
	{
		return entity is WorldItem { item: not null } dropped ? dropped.item.skin : entity.skinID;
	}

	private static void SetSkin(BaseEntity entity, string text)
	{
		var skin = ParseId(text);
		if (entity is BuildingBlock block)
		{
			if (skin != 0 && !block.blockDefinition.grades.Any(x => x.gradeBase.type == block.grade && x.gradeBase.skin == skin))
			{
				throw new FormatException("There is no such skin for this block.");
			}
			block.ChangeGradeAndSkin(block.grade, skin);
			return;
		}
		if (entity is WorldItem { item: not null } dropped)
		{
			dropped.item.skin = skin;
			// Weapons and tools have an entity of their own for the hands of whoever picks them up.
			if (dropped.item.GetHeldEntity() is BaseEntity held && held.IsValid())
			{
				held.skinID = skin;
				held.SendNetworkUpdate();
			}
		}
		else
		{
			entity.skinID = skin;
		}
		EntityMover.Rebuild(entity);
	}

	private static string Shorten(string text)
	{
		text = text.Trim();
		return text.Length > LongestText ? text[..LongestText] : text;
	}
}
