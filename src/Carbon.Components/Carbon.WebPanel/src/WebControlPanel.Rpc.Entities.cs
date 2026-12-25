using Facepunch;
using Newtonsoft.Json.Linq;

namespace Carbon;

public static partial class WebControlPanel
{
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesView)]
	private static void RPC_SearchEntities(BridgeRead read)
	{
		var maxCount = read.Int32().Clamp(1, 200);
		var filter = read.String();
		var range = EntitySearchRange.Parse(filter);

		using var matcher = new EntityMatcher(range.isValid ? range.filter : filter);
		using var entities = Pool.Get<PooledList<BaseEntity>>();

		switch (range.isValid)
		{
			case true:
			{
				Vis.Entities(range.position, range.range, entities, ~0, QueryTriggerInteraction.Ignore);
				for (int i = entities.Count - 1; i >= 0; i--)
				{
					var entity = entities[i];
					if (!entity.IsValid() || entity.IsDestroyed)
					{
						entities.RemoveAt(i);
						continue;
					}

					if (!matcher.Matches(entity))
					{
						entities.RemoveAt(i);
					}
				}

				if (entities.Count > maxCount)
				{
					entities.RemoveRange(maxCount, entities.Count - maxCount);
				}

				break;
			}
			case false:
			{
				var values = BaseNetworkable.serverEntities.entityList.Values;
				for (int i = 0; i < values.Count && entities.Count < maxCount; i++)
				{
					if (values[i] is BaseEntity entity && entity.IsValid() && !entity.IsDestroyed && matcher.Matches(entity))
					{
						entities.Add(entity);
					}
				}

				break;
			}
		}

		var write = StartRpcResponse();
		write.WriteObject(entities.Count);
		for (int i = 0; i < entities.Count; i++)
		{
			new EntityInfo(entities[i]).Serialize(write);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>
	/// Finds entities whose class, prefab or net ID contains a text. There are many entities but few prefabs, so it looks at the names of each prefab once.
	/// </summary>
	private readonly struct EntityMatcher(string filter) : IDisposable
	{
		private const int MaxDigits = 20;

		private readonly bool _isNumber = !string.IsNullOrEmpty(filter) && filter.All(x => x is >= '0' and <= '9');
		private readonly HashSet<uint> _matching = Pool.Get<HashSet<uint>>();
		private readonly HashSet<uint> _others = Pool.Get<HashSet<uint>>();

		public bool Matches(BaseEntity entity)
		{
			return string.IsNullOrEmpty(filter) || MatchesPrefab(entity) || (_isNumber && HasDigits(entity.net.ID.Value));
		}

		public void Dispose()
		{
			var matching = _matching;
			var others = _others;
			Pool.FreeUnmanaged(ref matching);
			Pool.FreeUnmanaged(ref others);
		}

		/// <summary>Entities without a prefab have 0, and nothing in common.</summary>
		private bool MatchesPrefab(BaseEntity entity)
		{
			var prefab = entity.prefabID;
			if (prefab != 0 && _matching.Contains(prefab))
			{
				return true;
			}
			if (prefab != 0 && _others.Contains(prefab))
			{
				return false;
			}
			const CompareOptions comparison = CompareOptions.OrdinalIgnoreCase;
			var isMatch = entity.GetType().Name.Contains(filter, comparison) || (entity.PrefabName ?? string.Empty).Contains(filter, comparison);
			(isMatch ? _matching : _others).Add(prefab);
			return isMatch;
		}

		/// <summary>Like looking in the text of the number, without making one.</summary>
		private bool HasDigits(ulong value)
		{
			Span<char> digits = stackalloc char[MaxDigits];
			var start = MaxDigits;
			do
			{
				digits[--start] = (char)('0' + (value % 10));
				value /= 10;
			}
			while (value > 0);
			return digits[start..].IndexOf(filter.AsSpan()) >= 0;
		}
	}

	private const int MaxEntityPlaces = 10000;

	/// <summary>Every prefab that is in the world, and how many there are of it.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesView)]
	private static void RPC_EntityKinds(BridgeRead read)
	{
		var filter = EntityFilter.Read(read);
		var kinds = Pool.Get<Dictionary<uint, (BaseEntity example, int count)>>();
		var values = BaseNetworkable.serverEntities.entityList.Values;
		for (int i = 0; i < values.Count; i++)
		{
			if (values[i] is not BaseEntity entity || !filter.Matches(entity))
			{
				continue;
			}
			kinds[entity.prefabID] = kinds.TryGetValue(entity.prefabID, out var kind) ? (kind.example, kind.count + 1) : (entity, 1);
		}

		var write = StartRpcResponse();
		write.WriteObject(kinds.Count);
		foreach (var kind in kinds)
		{
			write.WriteObject(kind.Key);
			write.WriteObject(kind.Value.example.PrefabName);
			write.WriteObject(kind.Value.example.ShortPrefabName);
			write.WriteObject(kind.Value.example.GetType().Name);
			write.WriteObject(kind.Value.count);
		}
		Pool.FreeUnmanaged(ref kinds);
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Where the entities of some prefabs are, in the world also for those attached to another.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesView)]
	private static void RPC_EntityPlaces(BridgeRead read)
	{
		var filter = EntityFilter.Read(read);
		var maxCount = read.Int32().Clamp(1, MaxEntityPlaces);
		var prefabCount = read.Int32();
		using var prefabs = Pool.Get<PooledHashSet<uint>>();
		for (int i = 0; i < prefabCount && read.Unread >= sizeof(uint); i++)
		{
			prefabs.Add(read.UInt32());
		}

		using var entities = Pool.Get<PooledList<BaseEntity>>();
		var total = 0;
		var values = BaseNetworkable.serverEntities.entityList.Values;
		for (int i = 0; i < values.Count; i++)
		{
			if (values[i] is not BaseEntity entity || !prefabs.Contains(entity.prefabID) || !filter.Matches(entity))
			{
				continue;
			}
			total++;
			if (entities.Count < maxCount)
			{
				entities.Add(entity);
			}
		}

		var write = StartRpcResponse();
		write.WriteObject(total);
		write.WriteObject(entities.Count);
		for (int i = 0; i < entities.Count; i++)
		{
			var entity = entities[i];
			var position = entity.transform.position;
			write.WriteObject(entity.net.ID.Value);
			write.WriteObject(entity.prefabID);
			write.WriteObject(position.x);
			write.WriteObject(position.y);
			write.WriteObject(position.z);
			write.WriteObject(entity.OwnerID);
		}
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesView)]
	private static void RPC_EntityDetails(BridgeRead read)
	{
		var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(read.UInt64())) as BaseEntity;
		if (!entity.IsValid())
		{
			return;
		}
		var write = StartRpcResponse();
		new DetailedEntityInfo(entity).Serialize(write);
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitySave(BridgeRead read)
	{
		var details = JObject.Parse(read.String(read.Int32()));
		var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(details["NetId"].ToObject<ulong>())) as BaseEntity;
		if (!entity.IsValid())
		{
			return;
		}

		var position = new Vector3(ReadNumber(details["PosX"]), ReadNumber(details["PosY"]), ReadNumber(details["PosZ"]));
		var rotation = new Vector3(ReadNumber(details["RotX"]), ReadNumber(details["RotY"]), ReadNumber(details["RotZ"]));

		entity.OwnerID = details["Owner"].ToObject<ulong>();
		entity.skinID = details["Skin"].ToObject<ulong>();
		entity.ServerPosition = position;
		entity.ServerRotation = Quaternion.Euler(rotation);

		if (entity is BasePlayer playerEntity)
		{
			var playerData = details["PlayerEntity"];
			playerEntity.metabolism.hydration.max = ReadNumber(playerData["MaxThirst"]);
			playerEntity.metabolism.hydration.value = ReadNumber(playerData["Thirst"]);
			playerEntity.metabolism.calories.max = ReadNumber(playerData["MaxHunger"]);
			playerEntity.metabolism.calories.value = ReadNumber(playerData["Hunger"]);
			playerEntity.metabolism.radiation_poison.max = ReadNumber(playerData["MaxRads"]);
			playerEntity.metabolism.radiation_poison.value = ReadNumber(playerData["Rads"]);
			playerEntity.metabolism.bleeding.max = ReadNumber(playerData["MaxBleed"]);
			playerEntity.metabolism.bleeding.value = ReadNumber(playerData["Bleed"]);
		}
		if (entity is BaseCombatEntity combatEntity)
		{
			var combatData = details["CombatEntity"];
			combatEntity.SetMaxHealth(ReadNumber(combatData["MaxHealth"]));
			combatEntity.SetHealth(ReadNumber(combatData["Health"]));
		}
		entity.SendNetworkUpdate();
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntityKill(BridgeRead read)
	{
		var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(read.UInt64())) as BaseEntity;
		if (!entity.IsValid())
		{
			return;
		}
		if (entity is BasePlayer playerEntity)
		{
			playerEntity.Hurt(playerEntity.MaxHealth() + 1);
		}
		else
		{
			entity.AdminKill();
		}
	}

	/// <summary>JSON can have NaN and infinity in it, which break the physics and the health of an entity.</summary>
	private static float ReadNumber(JToken token)
	{
		var value = token.ToObject<float>();
		return IsFinite(value) ? value : throw new FormatException($"{token.Path} isn't a number");
	}

	private static bool IsFinite(float value)
	{
		return !float.IsNaN(value) && !float.IsInfinity(value);
	}

	public struct EntityInfo(BaseEntity entity)
	{
		private ulong netId = entity.net.ID.Value;
		private string name = entity.name;
		private string shortName = entity.ShortPrefabName;
		private uint id = entity.prefabID;
		private int flags = (int)entity.flags;
		private float posX = entity.ServerPosition.x;
		private float posY = entity.ServerPosition.y;
		private float posZ = entity.ServerPosition.z;
		private float rotX = entity.ServerRotation.eulerAngles.x;
		private float rotY = entity.ServerRotation.eulerAngles.y;
		private float rotZ = entity.ServerRotation.eulerAngles.z;

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(netId);
			write.WriteObject(name);
			write.WriteObject(shortName);
			write.WriteObject(id);
			write.WriteObject(flags);
			write.WriteObject(posX);
			write.WriteObject(posY);
			write.WriteObject(posZ);
			write.WriteObject(rotX);
			write.WriteObject(rotY);
			write.WriteObject(rotZ);
		}
	}

	public struct DetailedEntityInfo(BaseEntity entity)
	{
		private ulong netId = entity.net.ID.Value;
		private string name = entity.name;
		private string shortName = entity.ShortPrefabName;
		private uint id = entity.prefabID;
		private string[] flags = entity.flags.ToString().Split(',');
		private string type = entity.GetType().Name;
		private float posX = entity.ServerPosition.x;
		private float posY = entity.ServerPosition.y;
		private float posZ = entity.ServerPosition.z;
		private float rotX = entity.ServerRotation.eulerAngles.x;
		private float rotY = entity.ServerRotation.eulerAngles.y;
		private float rotZ = entity.ServerRotation.eulerAngles.z;
		private ulong owner = entity.OwnerID;
		private ulong skin = entity.skinID;
		private BaseEntity parent = entity.GetParentEntity();
		private List<BaseEntity> children = entity.children;
		private BaseCombatEntity combatEntity = entity as BaseCombatEntity;
		private BasePlayer playerEntity = entity as BasePlayer;

		public void Serialize(BridgeWrite write, bool ignoreParent = false)
		{
			write.WriteObject(netId);
			write.WriteObject(name);
			write.WriteObject(shortName);
			write.WriteObject(id);
			write.WriteObject(flags.Length);
			for (int i = 0; i < flags.Length; i++)
			{
				write.WriteObject(flags[i]);
			}
			write.WriteObject(type);
			write.WriteObject(posX);
			write.WriteObject(posY);
			write.WriteObject(posZ);
			write.WriteObject(rotX);
			write.WriteObject(rotY);
			write.WriteObject(rotZ);
			write.WriteObject(owner);
			write.WriteObject(skin);
			write.WriteObject(parent.IsValid() && !ignoreParent);
			if (parent.IsValid() && !ignoreParent)
			{
				new DetailedEntityInfo(parent).Serialize(write);
			}
			using var alive = Pool.Get<PooledList<BaseEntity>>();
			for (int i = 0; i < children.Count; i++)
			{
				if (children[i].IsValid())
				{
					alive.Add(children[i]);
				}
			}
			write.WriteObject(alive.Count);
			for (int i = 0; i < alive.Count; i++)
			{
				new DetailedEntityInfo(alive[i]).Serialize(write, true);
			}
			write.WriteObject(combatEntity != null);
			if (combatEntity != null)
			{
				write.WriteObject((float)Math.Round(combatEntity.Health(), 2));
				write.WriteObject((float)Math.Round(combatEntity.MaxHealth(), 2));
			}
			write.WriteObject(playerEntity != null);
			if (playerEntity != null)
			{
				write.WriteObject(playerEntity.displayName);
				write.WriteObject(playerEntity.userID);
				write.WriteObject((float)Math.Round(playerEntity.metabolism.hydration.value, 2));
				write.WriteObject((float)Math.Round(playerEntity.metabolism.hydration.max, 2));
				write.WriteObject((float)Math.Round(playerEntity.metabolism.calories.value, 2));
				write.WriteObject((float)Math.Round(playerEntity.metabolism.calories.max, 2));
				write.WriteObject((float)Math.Round(playerEntity.metabolism.radiation_poison.value, 2));
				write.WriteObject((float)Math.Round(playerEntity.metabolism.radiation_poison.max, 2));
				write.WriteObject((float)Math.Round(playerEntity.metabolism.bleeding.value, 2));
				write.WriteObject((float)Math.Round(playerEntity.metabolism.bleeding.max, 2));
			}
		}
	}

	/// <summary>Which entities to look at: those of one owner, those around a place, or both.</summary>
	private struct EntityFilter
	{
		/// <summary>0 for anyone.</summary>
		private ulong owner;
		private float x;
		private float z;
		/// <summary>0 for the whole world.</summary>
		private float radius;

		public static EntityFilter Read(BridgeRead read)
		{
			EntityFilter filter = default;
			filter.owner = read.UInt64();
			filter.x = read.Float();
			filter.z = read.Float();
			filter.radius = read.Float();
			return filter;
		}

		public readonly bool Matches(BaseEntity entity)
		{
			if (!entity.IsValid() || entity.IsDestroyed || (owner != 0 && entity.OwnerID != owner))
			{
				return false;
			}
			if (radius <= 0)
			{
				return true;
			}
			var position = entity.transform.position;
			var (offsetX, offsetZ) = (position.x - x, position.z - z);
			return (offsetX * offsetX) + (offsetZ * offsetZ) <= radius * radius;
		}
	}

	public struct EntitySearchRange
	{
		public Vector3 position;
		public float range;
		public string filter;

		public readonly bool isValid => position != Vector3.zero && range > 0;

		public static EntitySearchRange Parse(string value)
		{
			if (!value.Contains(":"))
			{
				return default;
			}
			var split = value.Split(':');
			var coordinates = split[0].Split(' ');
			if (coordinates.Length < 3 || !float.TryParse(coordinates[0], out var x) || !float.TryParse(coordinates[1], out var y) ||
			    !float.TryParse(coordinates[2], out var z) || !float.TryParse(split[1], out var radius) || !IsFinite(x + y + z))
			{
				return default;
			}
			EntitySearchRange range = default;
			range.position = new Vector3(x, y, z);
			range.range = Math.Min(radius, World.Size);
			range.filter = split.Length >= 3 ? split[2] : null;
			return range;
		}
	}
}
