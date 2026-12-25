namespace Carbon;

/// <summary>
/// Accounts from before people signed in with Steam. Each has a password that decides who you are, and nothing here makes new ones.
/// They only stay so servers that use them keep working. To take passwords out, delete this file and what then doesn't compile.
/// </summary>
public static partial class WebControlPanel
{
	public partial class Config
	{
		/// <summary>If the accounts in WebAccounts can connect with their password. Turn it off once everyone signs in with Steam.</summary>
		public bool AllowPasswords = true;
		/// <summary>Accounts from before signing in with Steam. The password alone decides which one you get.</summary>
		public PasswordAccount[] WebAccounts = [];
	}

	public class PasswordAccount : Account
	{
		/// <summary>Password to connect with.</summary>
		public string Password;
	}

	private static bool HasPasswords => config.AllowPasswords && config.WebAccounts.Any(x => !string.IsNullOrEmpty(x.Password));

	private static PasswordAccount FindPasswordAccount(string password)
	{
		return config.AllowPasswords && !string.IsNullOrEmpty(password) ? Array.Find(config.WebAccounts, x => x.Password == password) : null;
	}

	private const int MaxWrongPasswords = 10;
	private static readonly TimeSpan _wrongPasswordsLast = TimeSpan.FromMinutes(10);
	/// <summary>By address. Sockets get checked on threads of their own, so only with a lock on it.</summary>
	private static readonly Dictionary<string, (int count, DateTime until)> wrongPasswords = [];

	private static bool HasGuessedTooMuch(string address)
	{
		lock (wrongPasswords)
		{
			return wrongPasswords.TryGetValue(address, out var tries) && tries.count >= MaxWrongPasswords && tries.until > DateTime.UtcNow;
		}
	}

	private static void CountWrongPassword(string address)
	{
		lock (wrongPasswords)
		{
			var now = DateTime.UtcNow;
			if (wrongPasswords.Count > 10_000)
			{
				wrongPasswords.Clear();
			}
			var count = wrongPasswords.TryGetValue(address, out var tries) && tries.until > now ? tries.count + 1 : 1;
			wrongPasswords[address] = (count, now + _wrongPasswordsLast);
			if (count == MaxWrongPasswords)
			{
				Logger.Warn($"{MaxWrongPasswords} wrong passwords for the Control Panel came from {address}. It has to wait {_wrongPasswordsLast.TotalMinutes:0} minutes");
			}
		}
	}

	private static void LoadPasswords()
	{
		config.WebAccounts = [.. (config.WebAccounts ?? []).Where(x => x != null)];
		foreach (var account in config.WebAccounts)
		{
			account.Permissions ??= new(false);
			account.Groups = [];
		}
	}

	private static void WarnAboutPasswords()
	{
		if (!HasPasswords)
		{
			return;
		}
		Logger.Warn($"Accounts of the Control Panel that still connect with a password: {string.Join(", ", config.WebAccounts.Select(x => x.Name))}. "
			+ (config.BridgeServer.Port != 0 ? "Without the relay, anyone who can listen in between can read it. " : string.Empty)
			+ "The owner can give them a Steam ID in the panel, under Accounts. c.webpanel.setpasswords false turns passwords off");
		if (config.Relay.Enabled && config.WebAccounts.Any(x => x.Password is not { Length: >= 12 }))
		{
			Logger.Warn("An account of the Control Panel has a password with less than 12 characters. With the relay on, anyone who knows the server's ID can try to guess it, so make it longer in config.webpanel.json");
		}
	}

	private static PasswordAccount FindPasswordAccountByName(string name)
	{
		return Array.Find(config.WebAccounts, x => (x.Name ?? string.Empty) == name);
	}

	/// <summary>Takes an account out and disconnects whoever uses it.</summary>
	private static void RemovePasswordAccount(PasswordAccount account)
	{
		config.WebAccounts = [.. config.WebAccounts.Where(x => x != account)];
		SaveConfig();
		CloseConnections(x => x.Reference == account);
	}
}
