namespace Oxide.Plugins;

/// <summary>Keeps a Hash&lt;BasePlayer, T&gt; field filled with the connected players. T needs a public Player field.</summary>
[AttributeUsage(AttributeTargets.Field)]
public class OnlinePlayersAttribute : Attribute;

/// <summary>Fills the <see cref="OnlinePlayersAttribute"/> fields of plugins.</summary>
internal abstract class OnlinePlayersField
{
	public abstract void Add(BasePlayer player);

	public abstract void Remove(BasePlayer player);

	public static OnlinePlayersField[] Find(RustPlugin plugin)
	{
		var fields = new List<OnlinePlayersField>();

		foreach (var field in plugin.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
		{
			if (!field.IsDefined(typeof(OnlinePlayersAttribute), true))
			{
				continue;
			}

			var arguments = field.FieldType.IsGenericType ? field.FieldType.GetGenericArguments() : [];

			if (arguments.Length != 2 || arguments[0] != typeof(BasePlayer) || field.FieldType.GetGenericTypeDefinition() != typeof(Hash<,>))
			{
				Logger.Warn($"[{plugin.Name}] The {field.Name} field is not a Hash with a BasePlayer key, online players won't be tracked");
				continue;
			}

			if (arguments[1].GetField("Player") is not { } player)
			{
				Logger.Warn($"[{plugin.Name}] The {arguments[1].Name} class has no public Player field, online players won't be tracked");
				continue;
			}

			var players = field.GetValue(plugin);

			if (players == null)
			{
				field.SetValue(plugin, players = Activator.CreateInstance(field.FieldType));
			}

			fields.Add((OnlinePlayersField)Activator.CreateInstance(typeof(Tracker<>).MakeGenericType(arguments[1]), players, player));
		}

		return fields.ToArray();
	}

	public static void Connected(BasePlayer player)
	{
		foreach (var field in GetAll())
		{
			field.Add(player);
		}
	}

	public static void Disconnected(BasePlayer player)
	{
		foreach (var field in GetAll())
		{
			field.Remove(player);
		}
	}

	private static IEnumerable<OnlinePlayersField> GetAll()
	{
		return ModLoader.Packages.SelectMany(x => x.Plugins).OfType<RustPlugin>().SelectMany(x => x.OnlinePlayers ?? []);
	}

	private sealed class Tracker<T>(Hash<BasePlayer, T> players, FieldInfo playerField) : OnlinePlayersField
	{
		private static readonly bool _takesPlayer = typeof(T).GetConstructor([typeof(BasePlayer)]) != null;

		public override void Add(BasePlayer player)
		{
			if (players.ContainsKey(player))
			{
				return;
			}

			// Without the cast the player would bind to CreateInstance(Type, bool), because Unity objects convert to bool
			var value = _takesPlayer ? Activator.CreateInstance(typeof(T), (object)player) : Activator.CreateInstance(typeof(T));
			playerField.SetValue(value, player);
			players[player] = (T)value;
		}

		public override void Remove(BasePlayer player)
		{
			players.Remove(player);
		}
	}
}
