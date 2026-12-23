namespace Carbon;

/// <summary>
/// Groups give their rights to every account in them. An account can do what it may itself, plus what any of its groups may.
/// </summary>
public static partial class WebControlPanel
{
	private const int MaxNameLength = 60;

	/// <summary>Adds a group, or changes the one with the old name. Whoever is listed is in it afterwards, and nobody else. Answers with what is wrong, or nothing.</summary>
	[WebCall]
	[WebCall.Condition.Owner]
	private static void RPC_SaveGroup(BridgeRead read)
	{
		var oldName = read.String(MaxNameLength);
		var name = read.String(MaxNameLength).Trim();
		var permissions = Permissions.Deserialize(read);
		var steamIds = ReadNames(read);
		if (name.Length == 0)
		{
			RpcResponse(read, "The group needs a name.");
			return;
		}
		var group = oldName.Length == 0 ? null : FindGroup(oldName);
		if (group == null && oldName.Length > 0)
		{
			RpcResponse(read, "This group is gone already.");
			return;
		}
		if (FindGroup(name) is { } other && other != group)
		{
			RpcResponse(read, "There is a group with this name already.");
			return;
		}
		if (group == null)
		{
			group = new();
			config.Groups = [.. config.Groups, group];
		}
		for (int i = 0; i < config.Accounts.Length; i++)
		{
			var account = config.Accounts[i];
			// By the old name first, so the ones that stay in it keep their place.
			var groups = account.Groups.Select(x => IsSameName(x, oldName) ? name : x).ToList();
			if (!steamIds.Contains(account.SteamId))
			{
				groups.RemoveAll(x => IsSameName(x, name));
			}
			else if (!groups.Exists(x => IsSameName(x, name)))
			{
				groups.Add(name);
			}
			account.Groups = [.. groups];
		}
		group.Name = name;
		group.Permissions = permissions;
		SaveConfig();
		Logger.Log($"{ownerAccount.Name} saved the Control Panel group {name}");
		RefreshRights();
		RpcResponse(read, string.Empty);
	}

	/// <summary>Takes a group away. Its accounts stay, without what it let them do.</summary>
	[WebCall]
	[WebCall.Condition.Owner]
	private static void RPC_RemoveGroup(BridgeRead read)
	{
		var group = FindGroup(read.String(MaxNameLength));
		if (group == null)
		{
			RpcResponse(read, "This group is gone already.");
			return;
		}
		config.Groups = [.. config.Groups.Where(x => x != group)];
		foreach (var account in config.Accounts)
		{
			account.Groups = [.. account.Groups.Where(x => !IsSameName(x, group.Name))];
		}
		SaveConfig();
		Logger.Log($"{ownerAccount.Name} removed the Control Panel group {group.Name}");
		RefreshRights();
		RpcResponse(read, string.Empty);
	}

	/// <summary>Puts an account in exactly these groups.</summary>
	[WebCall]
	[WebCall.Condition.Owner]
	private static void RPC_SetAccountGroups(BridgeRead read)
	{
		var steamId = read.String().Trim();
		var names = ReadNames(read);
		var account = Array.Find(config.Accounts, x => x.SteamId == steamId);
		if (account == null || account.SteamId.Length == 0)
		{
			RpcResponse(read, "This account is gone already.");
			return;
		}
		var groups = config.Groups.Where(x => names.Contains(x.Name)).Select(x => x.Name).ToArray();
		if (groups.Length != names.Count)
		{
			RpcResponse(read, "One of these groups is gone already.");
			return;
		}
		account.Groups = groups;
		SaveConfig();
		Logger.Log($"{ownerAccount.Name} put the Control Panel account {account.Name} [{steamId}] in {(groups.Length == 0 ? "no group" : string.Join(", ", groups))}");
		RefreshRights();
		RpcResponse(read, string.Empty);
	}

	/// <summary>After the accounts, where a panel that doesn't know groups stops reading.</summary>
	private static void WriteGroups(BridgeWrite write, Account[] accounts)
	{
		write.WriteObject(config.Groups.Length);
		foreach (var group in config.Groups)
		{
			write.WriteObject(group.Name);
			write.WriteObject(Permissions.Count);
			group.Permissions.Serialize(write);
		}
		foreach (var account in accounts)
		{
			var groups = account.Groups.Select(FindGroup).Where(x => x != null).Distinct().ToArray();
			write.WriteObject(groups.Length);
			foreach (var group in groups)
			{
				write.WriteObject(group.Name);
			}
		}
	}

	private static HashSet<string> ReadNames(BridgeRead read)
	{
		var names = new HashSet<string>();
		// Nobody has that many, so it's a broken message.
		for (int left = Math.Min(read.Int32(), 10_000); left > 0; left--)
		{
			names.Add(read.String(MaxNameLength));
		}
		return names;
	}

	private static bool IsSameName(string a, string b)
	{
		return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
	}

	private static Group FindGroup(string name)
	{
		return Array.Find(config.Groups, x => IsSameName(x.Name, name));
	}

	/// <summary>Cleans up what someone wrote into the config by hand.</summary>
	private static void LoadGroups()
	{
		var groups = new List<Group>();
		foreach (var group in config.Groups ?? [])
		{
			if (group == null)
			{
				continue;
			}
			group.Name = group.Name?.Trim() ?? string.Empty;
			group.Permissions ??= new(false);
			if (group.Name.Length is 0 or > MaxNameLength || groups.Exists(x => IsSameName(x.Name, group.Name)))
			{
				Logger.Warn($"A group of the Control Panel doesn't work: its Name in config.webpanel.json, \"{group.Name}\", has to be there, be different from the others and have at most {MaxNameLength} characters");
			}
			groups.Add(group);
		}
		config.Groups = [.. groups];
		foreach (var account in config.Accounts)
		{
			account.Groups = [.. (account.Groups ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())];
			foreach (var name in account.Groups.Where(x => FindGroup(x) == null))
			{
				Logger.Warn($"The account {account.Name} of the Control Panel is in the group {name}, but there is none with that name in config.webpanel.json");
			}
		}
	}

	/// <summary>Works out again what everyone may do, and tells the open panels of those it changed for.</summary>
	private static void RefreshRights()
	{
		foreach (var account in config.Accounts.Concat(config.WebAccounts))
		{
			var rights = new Permissions(false);
			rights.Add(account.Permissions);
			foreach (var name in account.Groups)
			{
				if (FindGroup(name) is { } group)
				{
					rights.Add(group.Permissions);
				}
			}
			if (rights.IsSame(account.Rights))
			{
				continue;
			}
			account.Rights = rights;
			SendPermissions(account);
		}
	}

	public class Group
	{
		/// <summary>Name of the group. Accounts list it under Groups.</summary>
		public string Name = string.Empty;
		/// <summary>What everyone in the group can see and do. Anything not listed is off.</summary>
		public Permissions Permissions = new(false);
	}
}
