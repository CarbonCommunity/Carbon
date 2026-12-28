using Facepunch;
using ProtoBuf;

namespace Carbon.Components;

public sealed class StoredModifiers
{
	public static Dictionary<ulong, Dictionary<uint, Data>> Entities = [];

	public static string GetSavePath() => $"{World.SaveFolderName}/{Path.GetFileNameWithoutExtension(World.SaveFileName)}.carbon.sav";

	public static bool HasLocalSave() => File.Exists(GetSavePath());

	public static void TryUpdateData<T>(BaseNetworkable entity, Data data, BaseNetworkable.SaveInfo info) where T : Data
	{
		if (!info.forDisk || !entity.IsValid() || Entities == null)
		{
			return;
		}

		var netId = entity.net.ID.Value;
		var id = TypeId<T>.Value;
		Dictionary<uint, Data> dict;

		if (data == null)
		{
			if (Entities.TryGetValue(netId, out dict))
			{
				dict.Remove(id);

				if (dict.Count == 0)
				{
					Entities.Remove(netId);
				}
			}
			return;
		}

		if (!Entities.TryGetValue(netId, out dict))
		{
			Entities[netId] = (dict = new());
		}

		dict[id] = data;
	}

	public static void TryGetData<T>(BaseNetworkable entity, ref T data, BaseNetworkable.LoadInfo info) where T : Data
	{
		if (!info.fromDisk || !entity.IsValid() || Entities == null)
		{
			return;
		}

		var netId = entity.net.ID.Value;
		var id = TypeId<T>.Value;

		if (Entities.TryGetValue(netId, out var dict) && dict.TryGetValue(id, out var entityData))
		{
			data = entityData as T;
		}
	}

	public static void Init()
	{
		var baseType = typeof(Data);
		var name = baseType.Assembly.GetName().Name;
		foreach (var assembly in AccessToolsEx.AllAssemblies())
		{
			try
			{
				// Asking for the types of an assembly loads all of them, and what they refer to
				if (!assembly.GetReferencedAssemblies().Any(x => x.Name == name))
				{
					continue;
				}

				foreach (var type in assembly.GetExportedTypes())
				{
					try
					{
						if (type != baseType && baseType.IsAssignableFrom(type))
						{
							type.GetMethod("Initialize", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, null);
						}
					}
					catch { } // we don't care
				}
			}
			catch { } // again, we don't care
		}
	}

	public static void Load()
	{
		if (!HasLocalSave())
		{
			return;
		}

		var savePath = GetSavePath();
		using (var file = File.OpenRead(savePath))
		{
			using (TimeMeasure.New("StoredModifiers.Load", warn: $"Carbon modifier entity data"))
			{
				Entities = Serializer.Deserialize<Dictionary<ulong, Dictionary<uint, Data>>>(file);
				Logger.Log($"Processed {Entities.Count} {Entities.Count.Plural("entity", "entities")} with Carbon modifier data");
			}
		}
	}

	public static void Save()
	{
		if (Entities.Count == 0 && !HasLocalSave())
		{
			return;
		}

		var savePath = GetSavePath();

		using (TimeMeasure.New("StoredModifiers.Save", warn: $"saved {Entities.Count:n0} entities"))
		{
			using var deadIds = Pool.Get<PooledList<ulong>>();
			foreach (var ent in Entities)
			{
				if (!BaseNetworkable.serverEntities.Find(new NetworkableId(ent.Key)))
				{
					deadIds.Add(ent.Key);
				}
			}
			for (int i = 0; i < deadIds.Count; i++)
			{
				Entities.Remove(deadIds[i]);
			}

			using (var file = File.Create(savePath))
			{
				Serializer.Serialize(file, Entities);
				Logger.Log($"Saved {Entities.Count:n0} {Entities.Count.Plural("ent", "ents")} with Carbon modifier data");
			}
		}
	}

	[ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
	public class Data;

	private static class TypeId<T> where T : Data
	{
		public static readonly uint Value = Vault.Pool.Get(typeof(T).Name);
	}
}
