using Facepunch;

namespace Oxide.Core.Libraries;

/// <summary>
/// Permission backend storing users and groups in SQLite.
/// </summary>
public class PermissionSql : Permission
{
	[Switch(Name = "-carbon.sqlpermsdb", Help = "Overrides the SQLite Permissions database path, aka the \"server/identity/carbon.perms.db\" file.")]
	public static string GetDatabasePath(string defaultValue = null) => CommandLineEx.GetArgumentResult("-carbon.sqlpermsdb", defaultValue);

	public PermissionDatabase db;
	internal bool UsersPreloaded { get; private set; }
	private int _transactionDepth;

	public void InitializeDb()
	{
		if (db != null)
		{
			return;
		}
		var path = GetDatabasePath(Path.Combine(ConVar.Server.filesStorageFolder, "carbon.perms.db"));
		db = new PermissionDatabase();
		db.Open(path, true);
		db.Execute("PRAGMA foreign_keys = ON");
		db.Execute("PRAGMA wal_autocheckpoint = 1000");
		db.Execute("PRAGMA busy_timeout = 5000");
		db.Execute("CREATE TABLE IF NOT EXISTS users ( userId TEXT PRIMARY KEY, lastSeenNickname TEXT, language TEXT )");
		db.Execute("CREATE TABLE IF NOT EXISTS groups ( groupName TEXT COLLATE NOCASE PRIMARY KEY, title TEXT, rank INTEGER, parentGroup TEXT )");

		db.Execute("CREATE TABLE IF NOT EXISTS userPerms (userId TEXT, permission TEXT, PRIMARY KEY (userId, permission), FOREIGN KEY (userId) REFERENCES users(userId) ON DELETE CASCADE)");
		db.Execute("CREATE TABLE IF NOT EXISTS userGroups (userId TEXT, groupName TEXT COLLATE NOCASE, PRIMARY KEY (userId, groupName), FOREIGN KEY (userId) REFERENCES users(userId) ON DELETE CASCADE, FOREIGN KEY (groupName) REFERENCES groups(groupName) ON DELETE CASCADE)");
		db.Execute("CREATE TABLE IF NOT EXISTS groupsPerms (groupName TEXT COLLATE NOCASE, permission TEXT, PRIMARY KEY (groupName, permission), FOREIGN KEY (groupName) REFERENCES groups(groupName) ON DELETE CASCADE)");
	}

	public override void SaveData()
	{
		db?.Execute("PRAGMA wal_checkpoint(FULL)");
	}

	public override void SaveUsers() { }

	public override void SaveGroups() { }

	public void MigrateFromProto(Permission database)
	{
		Logger.Log($"Migrating database..");

		var transaction = BeginImmediateTransaction();
		try
		{
			var totalPerms = 0;
			foreach (var perm in database.permset)
			{
				permset[perm.Key] = perm.Value;
				totalPerms += perm.Value.Count;
			}
			Logger.Log($" Migrating {database.permset.Count:n0} plugins with {totalPerms:n0} perms..");
			foreach (var group in database.groupdata)
			{
				CreateGroup(group.Key, group.Value.Title, group.Value.Rank);
				SetGroupParent(group.Key, group.Value.ParentGroup);
				foreach (var perm in group.Value.Perms)
				{
					GrantGroupPermission(group.Key, perm, null);
					db?.Execute("INSERT OR IGNORE INTO groupsPerms ( groupName, permission ) VALUES ( ?, ? )", group.Key, perm);
				}
				Logger.Log($" Group {group.Key} with {group.Value.Perms.Count} perms");
			}
			Logger.Log($" Migrating {database.userdata.Count:n0} users..");
			foreach (var user in database.userdata)
			{
				userdata[user.Key] = user.Value;
				CommitUser(user.Key, user.Value);
				foreach (var group in user.Value.Groups)
				{
					var selfGroup = group;
					if (!group.IsLower())
					{
						selfGroup = group.ToLowerInvariant();
					}
					AddUserGroup(user.Key, selfGroup);
					db?.Execute("INSERT OR IGNORE INTO userGroups ( userId, groupName ) VALUES ( ?, ? )", user.Key, selfGroup);
				}
				foreach (var perm in user.Value.Perms)
				{
					GrantUserPermission(user.Key, perm, null);
					db?.Execute("INSERT OR IGNORE INTO userPerms ( userId, permission ) VALUES ( ?, ? )", user.Key, perm);
				}
			}

			CommitTransaction(transaction);
		}
		catch
		{
			RollbackTransaction(transaction);
			throw;
		}

		Logger.Log($"Successfully migrated database!");
	}

	public void MigrateToProto(Permission database)
	{
		Logger.Log($"Migrating database..");
		database.groupdata = new Dictionary<string, GroupData>(database.groupdata, StringComparer.OrdinalIgnoreCase);
		database.userdata = new Dictionary<string, UserData>(database.userdata, StringComparer.OrdinalIgnoreCase);
		var totalPerms = 0;
		foreach (var perm in permset)
		{
			database.permset[perm.Key] = perm.Value;
			totalPerms += perm.Value.Count;
		}
		Logger.Log($" Migrating {database.permset.Count:n0} plugins with {totalPerms:n0} perms..");

		var groupdata = db.QueryAllGroups();
		foreach (var group in groupdata)
		{
			if (!string.IsNullOrEmpty(group.data.ParentGroup))
			{
				group.data.ParentGroup = group.data.ParentGroup.ToLowerInvariant();
			}
			database.groupdata[group.groupName] = group.data;
			Logger.Log($" Group {group.groupName} with {group.data.Perms.Count} perms");
		}
		var userdata = db.QueryUsers().ToList();
		Logger.Log($" Migrating {userdata.Count:n0} users..");
		foreach (var user in userdata)
		{
			if (user.data.Groups?.Count > 0)
			{
				user.data.Groups = new HashSet<string>(user.data.Groups.Select(g => g.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
			}
			database.userdata[user.userId] = user.data;
		}
		Logger.Log($"Successfully migrated database!");
	}

	#region Group

	public override bool CreateGroup(string group, string title, int rank)
	{
		if (base.CreateGroup(group, title, rank))
		{
			if (!group.IsLower())
			{
				group = group.ToLower();
			}
			db?.Execute("INSERT OR REPLACE INTO groups ( groupName, title, rank ) VALUES ( ?, ?, ? )", group, title, rank);
			return true;
		}

		return false;
	}

	public override bool RemoveGroup(string group)
	{
		if (base.RemoveGroup(group))
		{
			if (!group.IsLower())
			{
				group = group.ToLower();
			}
			db?.Execute("DELETE FROM groups WHERE groupName = ?", group);
			return true;
		}
		return false;
	}

	public override bool SetGroupTitle(string group, string title)
	{
		if (base.SetGroupTitle(group, title))
		{
			if (!group.IsLower())
			{
				group = group.ToLower();
			}
			db?.Execute("UPDATE groups SET title = ? WHERE groupName = ?", title, group);
			return true;
		}
		return false;
	}

	public override bool SetGroupRank(string group, int rank)
	{
		if (base.SetGroupRank(group, rank))
		{
			if (!group.IsLower())
			{
				group = group.ToLower();
			}
			db?.Execute("UPDATE groups SET rank = ? WHERE groupName = ?", rank, group);
			return true;
		}
		return false;
	}

	public override bool SetGroupParent(string group, string parent)
	{
		if (base.SetGroupParent(group, parent))
		{
			if (!group.IsLower())
			{
				group = group.ToLower();
			}
			db?.Execute("UPDATE groups SET parentGroup = ? WHERE groupName = ?", parent, group);
			return true;
		}
		return false;
	}

	public override bool GrantGroupPermission(string name, string perm, BaseHookable owner)
	{
		if (!base.GrantGroupPermission(name, perm, owner))
		{
			return false;
		}

		if (!name.IsLower())
		{
			name = name.ToLower();
		}
		if (!perm.IsLower())
		{
			perm = perm.ToLower();
		}

		if (perm.Length > 0 && perm[perm.Length - 1] == '*')
		{
			SqlInsertWildcardGroupPerms(name, perm, owner);
			return true;
		}

		db?.Execute("INSERT OR IGNORE INTO groupsPerms ( groupName, permission ) VALUES ( ?, ? )", name, perm);
		return true;
	}

	private void SqlInsertWildcardGroupPerms(string name, string perm, BaseHookable owner)
	{
		if (db == null) return;

		var prefixLen = perm.Length == 1 ? 0 : perm.Length - 1;

		var transaction = BeginImmediateTransaction();
		try
		{
			if (owner == null)
			{
				foreach (var kvp in permset)
				{
					var src = kvp.Value;
					if (src.Count == 0) continue;
					foreach (var s in src)
					{
						if (prefixLen > 0 && !StartsWithPrefix(s, perm, prefixLen)) continue;
						db.Execute("INSERT OR IGNORE INTO groupsPerms ( groupName, permission ) VALUES ( ?, ? )", name, s);
					}
				}
			}
			else if (permset.TryGetValue(owner, out var ownerSet) && ownerSet.Count > 0)
			{
				foreach (var s in ownerSet)
				{
					if (prefixLen > 0 && !StartsWithPrefix(s, perm, prefixLen)) continue;
					db.Execute("INSERT OR IGNORE INTO groupsPerms ( groupName, permission ) VALUES ( ?, ? )", name, s);
				}
			}
			CommitTransaction(transaction);
		}
		catch
		{
			RollbackTransaction(transaction);
			throw;
		}
	}

	public override bool RevokeGroupPermission(string name, string perm)
	{
		if (!base.RevokeGroupPermission(name, perm))
		{
			return false;
		}

		if (!name.IsLower())
		{
			name = name.ToLower();
		}
		if (!perm.IsLower())
		{
			perm = perm.ToLower();
		}

		if (perm.Length > 0 && perm[perm.Length - 1] == '*')
		{
			if (perm.Length == 1)
			{
				db?.Execute("DELETE FROM groupsPerms WHERE groupName = ?", name);
				return true;
			}

			db?.Execute("DELETE FROM groupsPerms WHERE groupName = ? AND permission LIKE ?", name, perm.Substring(0, perm.Length - 1) + "%");
			return true;
		}

		db?.Execute("DELETE FROM groupsPerms WHERE groupName = ? AND permission = ?", name, perm);
		return true;
	}

	#endregion

	#region Users

	public override UserData GetUserData(string id, bool addIfNotExisting = false)
	{
		if (!base.UserExists(id))
		{
			(string userId, UserData data) = db.QueryUser(id);

			if (!string.IsNullOrEmpty(userId) && data != null)
			{
				userdata.Add(userId, data);
			}
			else if (addIfNotExisting && id.IsSteamId())
			{
				UserData newData = new UserData();
				userdata[id] = newData;
				CommitUser(id, newData);
			}
		}
		return base.GetUserData(id, addIfNotExisting);
	}

	public override bool UserExists(string id)
	{
		if (base.UserExists(id))
		{
			return true;
		}

		if (string.IsNullOrEmpty(id))
		{
			return false;
		}

		(string userId, UserData data) = db.QueryUser(id);
		if (!string.IsNullOrEmpty(userId) && data != null)
		{
			userdata[userId] = data;
			return true;
		}

		return false;
	}

	public override bool UserExists(string id, out UserData data)
	{
		if (userdata.TryGetValue(id, out data))
		{
			return true;
		}

		if (string.IsNullOrEmpty(id))
		{
			return false;
		}

		(string userId, UserData dbData) = db.QueryUser(id);
		if (!string.IsNullOrEmpty(userId) && dbData != null)
		{
			userdata[userId] = dbData;
			data = dbData;
			return true;
		}

		return false;
	}

	public override void CommitUser(string userId, UserData data)
	{
		if (db == null)
		{
			return;
		}

		db.Execute(
			"INSERT INTO users ( userId, lastSeenNickname, language ) VALUES ( ?, ?, ? ) " +
			"ON CONFLICT(userId) DO UPDATE SET lastSeenNickname = excluded.lastSeenNickname, language = excluded.language",
			userId, data.LastSeenNickname, data.Language);
	}

	public override bool GrantUserPermission(string id, string perm, BaseHookable owner)
	{
		if (!PermissionExists(perm, owner))
		{
			return false;
		}

		var data = GetUserData(id);

		if (!perm.IsLower())
		{
			perm = perm.ToLower();
		}

		if (perm.Length > 0 && perm[perm.Length - 1] == '*')
		{
			return SqlGrantWildcardUser(data.Perms, perm, owner, id);
		}

		if (!data.Perms.Add(perm))
		{
			return false;
		}

		db?.Execute("INSERT OR IGNORE INTO userPerms ( userId, permission ) VALUES ( ?, ? )", id, perm);

		// OnUserPermissionGranted
		HookCaller.CallStaticHook(4054877424, id, perm);
		return true;
	}

	private bool SqlGrantWildcardUser(HashSet<string> target, string perm, BaseHookable owner, string id)
	{
		var prefixLen = perm.Length == 1 ? 0 : perm.Length - 1;

		using var added = Pool.Get<PooledList<string>>();

		if (owner == null)
		{
			foreach (var kvp in permset)
			{
				var src = kvp.Value;
				if (src.Count == 0) continue;
				foreach (var s in src)
				{
					if (prefixLen > 0 && !StartsWithPrefix(s, perm, prefixLen)) continue;
					if (target.Add(s)) added.Add(s);
				}
			}
		}
		else
		{
			if (!permset.TryGetValue(owner, out var ownerSet) || ownerSet.Count == 0)
			{
				return false;
			}

			foreach (var s in ownerSet)
			{
				if (prefixLen > 0 && !StartsWithPrefix(s, perm, prefixLen)) continue;
				if (target.Add(s)) added.Add(s);
			}
		}

		if (added.Count == 0) return false;

		if (db != null)
		{
			var transaction = BeginImmediateTransaction();
			try
			{
				for (var i = 0; i < added.Count; i++)
				{
					db.Execute("INSERT OR IGNORE INTO userPerms ( userId, permission ) VALUES ( ?, ? )", id, added[i]);
				}
				CommitTransaction(transaction);
			}
			catch
			{
				RollbackTransaction(transaction);
				throw;
			}
		}

		for (var i = 0; i < added.Count; i++)
		{
			// OnUserPermissionGranted
			HookCaller.CallStaticHook(4054877424, id, added[i]);
		}

		return true;
	}

	public override bool RevokeUserPermission(string id, string perm)
	{
		if (string.IsNullOrEmpty(perm))
		{
			return false;
		}

		var userData = GetUserData(id);
		if (userData.Perms.Count == 0) return false;

		if (!perm.IsLower())
		{
			perm = perm.ToLower();
		}

		if (perm.Length > 0 && perm[perm.Length - 1] == '*')
		{
			if (perm.Length == 1)
			{
				using var snapshot = Pool.Get<PooledList<string>>();
				snapshot.AddRange(userData.Perms);

				db?.Execute("DELETE FROM userPerms WHERE userId = ?", id);
				userData.Perms.Clear();

				for (var i = 0; i < snapshot.Count; i++)
				{
					// OnUserPermissionRevoked
					HookCaller.CallStaticHook(1879829838, id, snapshot[i]);
				}
				return true;
			}

			return SqlRevokeWildcardUser(userData.Perms, perm, id);
		}

		if (!userData.Perms.Remove(perm))
		{
			return false;
		}

		db?.Execute("DELETE FROM userPerms WHERE userId = ? AND permission = ?", id, perm);

		// OnUserPermissionRevoked
		HookCaller.CallStaticHook(1879829838, id, perm);
		return true;
	}

	private bool SqlRevokeWildcardUser(HashSet<string> perms, string perm, string id)
	{
		var prefixLen = perm.Length - 1;

		using var matched = Pool.Get<PooledList<string>>();
		foreach (var s in perms)
		{
			if (StartsWithPrefix(s, perm, prefixLen)) matched.Add(s);
		}

		if (matched.Count == 0) return false;

		if (db != null)
		{
			var transaction = BeginImmediateTransaction();
			try
			{
				for (var i = 0; i < matched.Count; i++)
				{
					db.Execute("DELETE FROM userPerms WHERE userId = ? AND permission = ?", id, matched[i]);
				}
				CommitTransaction(transaction);
			}
			catch
			{
				RollbackTransaction(transaction);
				throw;
			}
		}

		for (var i = 0; i < matched.Count; i++)
		{
			var s = matched[i];
			if (perms.Remove(s))
			{
				// OnUserPermissionRevoked
				HookCaller.CallStaticHook(1879829838, id, s);
			}
		}

		return true;
	}

	public override void AddUserGroup(string id, string name, bool addIfNotExisting = false)
	{
		if (!name.IsLower())
		{
			name = name.ToLower();
		}
		if (!GroupExists(name) || !GetUserData(id, addIfNotExisting).Groups.Add(name))
		{
			return;
		}

		db?.Execute("INSERT OR IGNORE INTO userGroups ( userId, groupName ) VALUES ( ?, ? )", id, name);

		// OnUserGroupAdded
		HookCaller.CallStaticHook(3116013984, id, name);
	}

	public override void RemoveUserGroup(string id, string name)
	{
		if (!name.IsLower())
		{
			name = name.ToLower();
		}

		if (name.Length == 1 && name[0] == '*')
		{
			var userData = GetUserData(id);
			if (userData.Groups.Count == 0) return;

			using var snapshot = Pool.Get<PooledList<string>>();
			snapshot.AddRange(userData.Groups);

			userData.Groups.Clear();
			db?.Execute("DELETE FROM userGroups WHERE userId = ?", id);

			for (var i = 0; i < snapshot.Count; i++)
			{
				// OnUserGroupRemoved
				HookCaller.CallStaticHook(1018697706, id, snapshot[i]);
			}
			return;
		}

		if (!groupdata.ContainsKey(name)) return;

		var ud = GetUserData(id);
		if (ud.Groups.Count == 0 || !ud.Groups.Remove(name))
		{
			return;
		}

		db?.Execute("DELETE FROM userGroups WHERE userId = ? AND groupName = ?", id, name);

		// OnUserGroupRemoved
		HookCaller.CallStaticHook(1018697706, id, name);
	}

	public override KeyValuePair<string, UserData> FindUser(string id)
	{
		GetUserData(id);
		return base.FindUser(id);
	}

	private bool BeginImmediateTransaction()
	{
		if (db == null) return false;

		if (_transactionDepth == 0)
		{
			_transactionDepth = 1;
			db.Execute("BEGIN IMMEDIATE TRANSACTION");
			return true;
		}

		return false;
	}

	private void CommitTransaction(bool ownsTransaction)
	{
		if (db == null || !ownsTransaction) return;

		_transactionDepth = 0;
		db.Execute("COMMIT");
	}

	private void RollbackTransaction(bool ownsTransaction)
	{
		if (db == null || !ownsTransaction) return;

		_transactionDepth = 0;
		db.Execute("ROLLBACK");
	}

	#endregion

	public override void Dispose()
	{
		base.Dispose();
		db.Close();
		db = null;
	}

	public override void LoadFromDatafile()
	{
		InitializeDb();
		LoadGroups();

		var playerDefaultGroup = PermissionsConfig.Current.PlayerDefaultGroup;
		var adminDefaultGroup = PermissionsConfig.Current.AdminDefaultGroup;
		var moderatorDefaultGroup = PermissionsConfig.Current.ModeratorDefaultGroup;

		if (!string.IsNullOrEmpty(playerDefaultGroup) && !GroupExists(playerDefaultGroup))
			CreateGroup(playerDefaultGroup, playerDefaultGroup.ToCamelCase(), 0);
		if (!string.IsNullOrEmpty(adminDefaultGroup) && !GroupExists(adminDefaultGroup))
			CreateGroup(adminDefaultGroup, adminDefaultGroup.ToCamelCase(), 1);
		if (!string.IsNullOrEmpty(moderatorDefaultGroup) && !GroupExists(moderatorDefaultGroup))
			CreateGroup(moderatorDefaultGroup, moderatorDefaultGroup.ToCamelCase(), 1);

		UsersPreloaded = PermissionsConfig.Current.SqlPermissionUserPreload;
		if (UsersPreloaded)
		{
			var userdata = db.QueryUsers();
			foreach (var user in userdata)
			{
				this.userdata[user.userId] = user.data;
			}
		}

		IsLoaded = true;
	}

	public void LoadGroups()
	{
		var groups = db.QueryAllGroups();
		foreach (var group in groups)
		{
			groupdata[group.groupName] = group.data;
		}
	}

	public class PermissionDatabase : Facepunch.Sqlite.Database
	{
		public IEnumerable<(string groupName, GroupData data)> QueryAllGroups()
		{
			return this.ExecuteAndReadQueryResults(Prepare("SELECT groupName, title, rank, parentGroup FROM groups"), ReadGroupRow);
		}
		public (string groupName, GroupData data) ReadGroupRow(IntPtr stmHandle)
		{
			var group = new GroupData();
			var groupName = GetColumnValue<string>(stmHandle, 0);
			group.Title = GetColumnValue<string>(stmHandle, 1);
			group.Rank = GetColumnValue<int>(stmHandle, 2);
			group.ParentGroup = GetColumnValue<string>(stmHandle, 3);
			var perms = QueryGroupPermissions(groupName);
			foreach (var perm in perms)
			{
				group.Perms.Add(perm);
			}
			return (groupName, group);
		}

		public IEnumerable<string> QueryGroupPermissions(string groupName)
		{
			var stmHandle = Prepare("SELECT groupName, permission FROM groupsPerms WHERE groupName = ?");
			Bind(stmHandle, 1, groupName);
			return this.ExecuteAndReadQueryResults(stmHandle, ReadStringRow);
		}
		public string ReadStringRow(IntPtr stmHandle)
		{
			return GetColumnValue<string>(stmHandle, 1);
		}

		public IEnumerable<(string userId, UserData data)> QueryUsers()
		{
			return this.ExecuteAndReadQueryResults(Prepare("SELECT * FROM users"), ReadUserRow);
		}
		internal IEnumerable<(string id, string name)> SearchUserNames(string filter)
		{
			for (var i = 0; i < filter.Length; i++)
			{
				if (filter[i] <= 127) continue;

				// SQLite's lower() only folds ASCII.
				var names = Prepare("SELECT userId, lastSeenNickname FROM users WHERE length(lastSeenNickname) != length(CAST(lastSeenNickname AS BLOB))");
				return ExecuteAndReadQueryResults(names, ReadUserName);
			}
			var statement = Prepare("SELECT userId, lastSeenNickname FROM users WHERE instr(userId, ?) OR instr(lower(lastSeenNickname), lower(?))");
			Bind(statement, 1, filter);
			Bind(statement, 2, filter);
			return ExecuteAndReadQueryResults(statement, ReadUserName);
		}
		private static (string id, string name) ReadUserName(IntPtr row) => (GetColumnValue<string>(row, 0), GetColumnValue<string>(row, 1));
		internal UserData QueryUserById(string id)
		{
			var statement = Prepare("SELECT * FROM users WHERE userId = ?");
			Bind(statement, 1, id);
			return ExecuteAndReadQueryResults(statement, ReadUserRow).FirstOrDefault().data;
		}
		public (string userId, UserData data) QueryUser(string id)
		{
			var stmHandle = Prepare("SELECT * FROM users WHERE userId = ? OR LOWER(lastSeenNickname) = LOWER(?)");
			Bind(stmHandle, 1, id);
			Bind(stmHandle, 2, id);
			return this.ExecuteAndReadQueryResults(stmHandle, ReadUserRow).FirstOrDefault();
		}
		public (string userId, UserData data) ReadUserRow(IntPtr stmHandle)
		{
			var user = new UserData();
			var userId = GetColumnValue<string>(stmHandle, 0);
			user.LastSeenNickname = GetColumnValue<string>(stmHandle, 1);
			user.Language = GetColumnValue<string>(stmHandle, 2);
			var perms = QueryUserPermissions(userId);
			foreach (var perm in perms)
			{
				user.Perms.Add(perm);
			}
			var groups = QueryUserGroups(userId);
			foreach (var group in groups)
			{
				user.Groups.Add(group);
			}
			return (userId, user);
		}
		public IEnumerable<string> QueryUserPermissions(string userId)
		{
			var stmHandle = Prepare("SELECT userId, permission FROM userPerms WHERE userId = ?");
			Bind(stmHandle, 1, userId);
			return this.ExecuteAndReadQueryResults(stmHandle, ReadStringRow);
		}
		public IEnumerable<string> QueryUserGroups(string userId)
		{
			var stmHandle = Prepare("SELECT userId, groupName FROM userGroups WHERE userId = ?");
			Bind(stmHandle, 1, userId);
			return this.ExecuteAndReadQueryResults(stmHandle, ReadStringRow);
		}
	}
}
