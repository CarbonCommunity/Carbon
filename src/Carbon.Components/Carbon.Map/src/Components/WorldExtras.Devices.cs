using Newtonsoft.Json;

namespace Carbon.Components;

/// <summary>Settings of single devices, which maps made with RustEdit bring along: card readers, timers, turrets, elevators and more.</summary>
public static partial class WorldExtras
{
	/// <summary>More outputs than any device needs. Maps feed dozens of lamps from one generator.</summary>
	private const int MostOutputs = 128;

	/// <summary>Rounds a turret that never runs out always has at least.</summary>
	private const int TurretAmmo = 200;

	private static readonly List<AutoTurret> _turrets = [];
	private static readonly HashSet<ulong> _cardReaders = [];

	/// <summary>Gives a device more outputs than it comes with. Players' games go by how many the server says there are.</summary>
	private static void GrowOutputs(IOEntity entity, int count)
	{
		var old = entity.outputs.Length;

		if (old == 0)
		{
			throw new ArgumentException("It has no outputs");
		}

		if (old >= count)
		{
			return;
		}

		var outputs = entity.outputs;
		var like = outputs[old - 1];
		Array.Resize(ref outputs, count);

		for (var i = old; i < count; i++)
		{
			outputs[i] = new IOEntity.IOSlot
			{
				niceName = like.niceName,
				type = like.type,
				importance = like.importance,
				handlePosition = like.handlePosition,
				handleDirection = like.handleDirection,
				connectedTo = new IOEntity.IORef()
			};
		}

		entity.outputs = outputs;
	}

	/// <summary>
	/// Rust leaves a card reader open until the puzzle of its monument starts over. One that was put on the map by hand
	/// has no puzzle, so it would stay open for good.
	/// </summary>
	internal static void CloseReader(CardReader cardReader)
	{
		if (_cardReaders.Contains(cardReader.net.ID.Value))
		{
			cardReader.Invoke(cardReader.CancelAccess, cardReader.accessDuration);
		}
	}

	private static void ApplyDevice(BaseEntity entity, DeviceData device, bool isNew)
	{
		if (device == null)
		{
			return;
		}

		// Rust doesn't save these.
		switch (entity)
		{
			case CardReader cardReader:
				if (device.Level is { } level)
				{
					cardReader.accessLevel = level;
					cardReader.SetFlagLocal(cardReader.AccessLevel1, level == 1);
					cardReader.SetFlagLocal(cardReader.AccessLevel2, level == 2);
					cardReader.SetFlagLocal(cardReader.AccessLevel3, level == 3);
				}

				cardReader.accessDuration = device.Seconds ?? cardReader.accessDuration;
				break;

			case PressButton pressButton:
				pressButton.pressDuration = device.Seconds ?? pressButton.pressDuration;
				break;

			case TimerSwitch timerSwitch:
				timerSwitch.timerLength = device.Seconds ?? timerSwitch.timerLength;
				break;

			case DoorManipulator doorManipulator when device.Action is >= 0 and <= 2:
				doorManipulator.powerAction = (DoorManipulator.DoorEffect)device.Action;
				break;

			case AutoTurret turret when device.EndlessAmmo && turret is not NPCAutoTurret:
				_turrets.Add(turret);
				break;
		}

		if (isNew)
		{
			ApplyNewDevice(entity, device);
		}

		entity.SendNetworkUpdate();
	}

	/// <summary>What is in the save from then on.</summary>
	private static void ApplyNewDevice(BaseEntity entity, DeviceData device)
	{
		switch (entity)
		{
			case Elevator elevator when device.Floor is { } floor:
				elevator.Floor = floor;
				elevator.SetFlagLocal(Elevator.TopFloorFlag, device.IsTop);
				break;

			case RFBroadcaster broadcaster when device.Frequency is { } frequency:
				broadcaster.SetFrequency(frequency);
				break;

			case RFReceiver receiver when device.Frequency is { } frequency:
				receiver.SetFrequency(frequency);
				break;

			case ElectricalBranch branch when device.Branch is { } amount:
				branch.branchAmount = amount;
				break;

			case PowerCounter counter:
				counter.targetCounterNumber = device.Target ?? counter.targetCounterNumber;
				counter.SetFlagLocal(PowerCounter.Flag_ShowPassthrough, device.Passthrough);
				break;

			case PoweredRemoteControlEntity camera when !string.IsNullOrEmpty(device.Identifier) && entity is not AutoTurret:
				camera.UpdateIdentifier(device.Identifier);
				break;

			case Telephone telephone when !string.IsNullOrEmpty(device.PhoneName):
				telephone.Controller.UpdatePhoneName(device.PhoneName);
				break;

			case AutoTurret turret when turret is not NPCAutoTurret:
				turret.SetFlagLocal(AutoTurret.Flag_Peacekeeper, device.Peacekeeper);

				if (!string.IsNullOrEmpty(device.Weapon) && turret.inventory.GetSlot(0) == null && ItemManager.CreateByName(device.Weapon) is { } weapon &&
					!weapon.MoveToContainer(turret.inventory, 0))
				{
					weapon.Remove();
				}

				break;
		}
	}

	private static void FillTurrets()
	{
		for (var i = _turrets.Count - 1; i >= 0; i--)
		{
			var turret = _turrets[i];

			if (turret == null || turret.IsDestroyed)
			{
				_turrets.RemoveAt(i);
				continue;
			}

			// It takes the weapon a moment to be there.
			if (turret.GetDesiredAmmo() is not { } ammo)
			{
				continue;
			}

			var left = turret.GetTotalAmmo();

			if (left >= TurretAmmo)
			{
				continue;
			}

			turret.inventory.AddItem(ammo, TurretAmmo - left, 0uL, ItemContainer.LimitStack.All);
			turret.UpdateTotalAmmo();
			turret.EnsureReloaded();
		}
	}

	/// <summary>Only what a map sets is there.</summary>
	public class DeviceData
	{
		/// <summary>How long a door stays open, a button stays pressed, or a timer runs.</summary>
		[JsonProperty("seconds")] public float? Seconds { get; set; }

		/// <summary>The card a reader takes: 1 green, 2 blue, 3 red.</summary>
		[JsonProperty("level")] public int? Level { get; set; }
		[JsonProperty("frequency")] public int? Frequency { get; set; }

		/// <summary>The power a branch sends its second way.</summary>
		[JsonProperty("branch")] public int? Branch { get; set; }

		/// <summary>What a counter counts to.</summary>
		[JsonProperty("target")] public int? Target { get; set; }
		[JsonProperty("passthrough")] public bool Passthrough { get; set; }

		/// <summary>The name of a camera.</summary>
		[JsonProperty("identifier")] public string Identifier { get; set; }
		[JsonProperty("phoneName")] public string PhoneName { get; set; }

		/// <summary>What a door controller does with power: 0 closes, 1 opens, 2 turns it around.</summary>
		[JsonProperty("action")] public int? Action { get; set; }

		/// <summary>The short name of what a turret holds.</summary>
		[JsonProperty("weapon")] public string Weapon { get; set; }
		[JsonProperty("endlessAmmo")] public bool EndlessAmmo { get; set; }
		[JsonProperty("peacekeeper")] public bool Peacekeeper { get; set; }

		/// <summary>Which floor an elevator is, 0 is the lowest.</summary>
		[JsonProperty("floor")] public int? Floor { get; set; }
		[JsonProperty("isTop")] public bool IsTop { get; set; }

		/// <summary>What a building block is made of, 0 is twigs and 4 is armored.</summary>
		[JsonProperty("grade")] public int? Grade { get; set; }

		/// <summary>The color of a building block, the game counts them from 1.</summary>
		[JsonProperty("color")] public uint? Color { get; set; }

		/// <summary>The wallpaper of a building block, on its soft and on its hard side. Null for a side without any.</summary>
		[JsonProperty("papers")] public WallpaperData[] Papers { get; set; }
	}
}
