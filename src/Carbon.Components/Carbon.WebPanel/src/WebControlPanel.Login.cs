using System.Collections.Concurrent;
using Facepunch;
using Facepunch.Math;
using Newtonsoft.Json;

namespace Carbon;

/// <summary>
/// How someone gets in. There are no passwords: Steam says who it is once, and after that the browser proves it's the same one.
/// 1. LoginHello: the panel sends random bytes. The server answers with its public key, random bytes of its own and a signature over both,
///    so the panel knows which server this is.
/// 2. Login: the panel sends the public key of this browser and a signature over the random bytes and the server's ID.
///    A key the server knows is in. Any other one needs a sign-in from Steam that was made for this server and this key.
/// The browser never gives its private key away and the server only keeps the public one, so there is nothing worth stealing in the files here.
/// The other part is app/tools/server/ in the Carbon.Documentation repository.
/// </summary>
public static partial class WebControlPanel
{
	private const string LOGIN = "RPC_Login";
	private const int LoginVersion = 1;
	private const int MaxDevices = 10;
	private const int MaxFailedLogins = 10;
	private const int MaxChecksAtOnce = 4;
	private const int MaxWaitingSignatures = 100;
	private const int SecondsInDay = 24 * 60 * 60;
	private const int DeviceDays = 30;

	private const ushort CloseTookTooLong = 4000;
	private const ushort CloseSignedOut = 4011;

	private static readonly TimeSpan _loginWithin = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan _failedLoginsLast = TimeSpan.FromMinutes(10);

	private static Dictionary<string, List<Device>> devices = [];
	/// <summary>The key of the browser behind each connection, by the connection's number.</summary>
	private static readonly Dictionary<int, string> connectionDevices = [];
	private static readonly Dictionary<string, (int count, DateTime until)> failedLogins = [];
	private static readonly ConcurrentQueue<Action> steamAnswers = new();
	/// <summary>Anyone can ask for signatures and send some to check, which takes too long for the server's frame.</summary>
	private static readonly WorkQueue signatures = new("Carbon.WebPanel.Login", 1, MaxWaitingSignatures);
	private static int steamChecks;
	private static DateTime nextLoginSweep;

	/// <summary>What the panel shows a text for. Only add at the end.</summary>
	private enum LoginResult
	{
		Ok,
		NeedsSteam,
		Invalid,
		NoAccess,
		NoOwner,
		SteamUnreachable,
		TooManyTries,
		WrongTime
	}

	/// <summary>In the place of the account until someone is signed in.</summary>
	private sealed class PendingLogin
	{
		public readonly DateTime Since = DateTime.UtcNow;
		public string PanelNonce;
		public string ServerNonce;
		public bool IsUsed;
		/// <summary>It came with a password, as panels did once. All it gets to hear is that it needs Steam.</summary>
		public bool HasPassword;
	}

	/// <summary>A browser that signed in with Steam.</summary>
	public class Device
	{
		public string Key;
		public string Name;
		public int Added;
		public int LastUsed;
	}

	[WebCall(BeforeLogin = true)]
	private static void RPC_LoginHello(BridgeRead read)
	{
		if (read.Connection.Reference is not PendingLogin { ServerNonce: null } login || GetServerKey() is not { } key)
		{
			return;
		}
		var version = read.Int32();
		var nonce = read.StringRaw(64);
		if (version != LoginVersion || nonce.Length < 40 || signatures.IsFull)
		{
			read.Connection.Socket.Close(CloseTookTooLong);
			return;
		}
		login.PanelNonce = nonce;
		login.ServerNonce = BridgeRelayKey.CreateNonce();
		var text = $"carbon-panel-1 hello {login.PanelNonce} {login.ServerNonce}";
		AnswerWhenDone(read, signatures.Run(() => key.SignText(text)), (write, signature) =>
		{
			write.WriteObject(key.PublicKeyText);
			write.WriteObject(login.ServerNonce);
			write.WriteObject(signature ?? string.Empty);
		});
	}

	[WebCall(BeforeLogin = true)]
	private static void RPC_Login(BridgeRead read)
	{
		if (read.Connection.Reference is not PendingLogin { ServerNonce: not null, IsUsed: false } login || GetServerKey() is not { } key)
		{
			return;
		}
		login.IsUsed = true;
		var connection = read.Connection;
		var deviceKey = read.StringRaw(128);
		var signature = read.StringRaw(128);
		var answer = read.StringRaw(8192);
		var deviceName = read.String(60);

		if (signatures.IsFull)
		{
			AnswerLogin(connection, LoginResult.TooManyTries);
			return;
		}
		var text = $"carbon-panel-1 login {key.Id} {login.PanelNonce} {login.ServerNonce} {deviceKey}";
		WhenDone(connection, signatures.Run(() => BridgeRelayKey.VerifyText(deviceKey, text, signature)), isRight =>
		{
			if (isRight)
			{
				LogInWithKey(connection, login, key, deviceKey, answer, deviceName);
				return;
			}
			AnswerLogin(connection, LoginResult.Invalid);
		});
	}

	/// <summary>After the browser proved that the key is its own.</summary>
	private static void LogInWithKey(BridgeConnection connection, PendingLogin login, BridgeRelayKey key, string deviceKey, string answer, string deviceName)
	{
		if (answer.Length == 0)
		{
			if (FindDevice(deviceKey, out var known) is { } steamId && FindAccount(steamId) is { } account)
			{
				known.LastUsed = Epoch.Current;
				SaveDevices();
				LetIn(connection, account, deviceKey);
				return;
			}
			AnswerLogin(connection, LoginResult.NeedsSteam);
			return;
		}

		var address = connection.Socket.ConnectionInfo.ClientIpAddress;
		var group = BridgeRelay.GroupOf(address);
		if (IsLockedOut(group) || steamChecks >= MaxChecksAtOnce)
		{
			AnswerLogin(connection, LoginResult.TooManyTries);
			return;
		}
		var result = SteamSignIn.Read(answer, SteamSignIn.GetState(key.Id, deviceKey), config.Pages, out var fields, out var claimed);
		if (result != SteamSignIn.Result.Ok)
		{
			CountFailedLogin(group);
			AnswerLogin(connection, result == SteamSignIn.Result.WrongTime ? LoginResult.WrongTime : LoginResult.Invalid);
			return;
		}

		var number = connection.Id;
		steamChecks++;
		Task.Run(() =>
		{
			var verdict = SteamSignIn.Ask(fields);
			steamAnswers.Enqueue(() =>
			{
				steamChecks--;
				// It can have gone in the meantime, and connections get used again.
				if (server == null || !server.Connections.TryGetValue(number, out var current) || current != connection || connection.Reference != login)
				{
					return;
				}
				FinishSteamLogin(connection, verdict, claimed, deviceKey, deviceName, group);
			});
		});
	}

	private static void FinishSteamLogin(BridgeConnection connection, SteamSignIn.Result verdict, string steamId, string deviceKey, string deviceName, string group)
	{
		if (verdict != SteamSignIn.Result.Ok)
		{
			CountFailedLogin(group);
			AnswerLogin(connection, verdict == SteamSignIn.Result.Unreachable ? LoginResult.SteamUnreachable : LoginResult.Invalid);
			return;
		}
		var address = connection.Socket.ConnectionInfo.ClientIpAddress;
		if (FindAccount(steamId) is not { } account)
		{
			CountFailedLogin(group);
			Logger.Warn($"{steamId} signed in to the Control Panel with Steam from {address}, but has no account");
			AnswerLogin(connection, ownerAccount == null ? LoginResult.NoOwner : LoginResult.NoAccess, steamId);
			return;
		}
		failedLogins.Remove(group);
		AddDevice(steamId, deviceKey, deviceName);
		Logger.Log($"{account.Name} [{steamId}] signed in to the Control Panel with Steam from {address}");
		LetIn(connection, account, deviceKey);
	}

	private static void LetIn(BridgeConnection connection, Account account, string deviceKey)
	{
		connection.Reference = account;
		connectionDevices[connection.Id] = deviceKey;
		(connection.Socket as BridgeRelay.Panel)?.SignedIn();
		(connection.Socket as BridgeEncryptedSocket)?.SignedIn();
		Analytics.webcontrolpanel_clientconnect();
		AnswerLogin(connection, LoginResult.Ok, account.SteamId, account.Name, account.IsOwner);
	}

	private static void AnswerLogin(BridgeConnection connection, LoginResult result, string steamId = "", string name = "", bool isOwner = false)
	{
		var write = StartRpcResponse(LOGIN);
		write.WriteObject((int)result);
		write.WriteObject(steamId);
		write.WriteObject(name);
		write.WriteObject(isOwner);
		SendRpcResponse(connection, write);
	}

	/// <summary>Forgets the browser this came from. It has to go through Steam again.</summary>
	[WebCall]
	private static void RPC_SignOut(BridgeRead read)
	{
		if (read.Connection.Reference is not Account account || !connectionDevices.TryGetValue(read.Connection.Id, out var deviceKey))
		{
			return;
		}
		if (devices.TryGetValue(account.SteamId, out var known) && known.RemoveAll(x => x.Key == deviceKey) > 0)
		{
			SaveDevices();
		}
		CloseConnections(x => connectionDevices.TryGetValue(x.Id, out var key) && key == deviceKey);
	}

	private static void RunLogins()
	{
		while (steamAnswers.TryDequeue(out var finish))
		{
			try
			{
				finish();
			}
			catch (Exception ex)
			{
				Logger.Error("Failed WebControlPanel login", ex);
			}
		}

		var now = DateTime.UtcNow;
		if (now < nextLoginSweep)
		{
			return;
		}
		nextLoginSweep = now + TimeSpan.FromSeconds(5);
		CloseConnections(x => x.Reference is PendingLogin login && now - login.Since > _loginWithin, CloseTookTooLong);
	}

	private static void CloseConnections(Func<BridgeConnection, bool> filter, ushort code = CloseSignedOut)
	{
		if (server == null)
		{
			return;
		}
		using var closing = Pool.Get<PooledList<BridgeConnection>>();
		for (int i = 0; i < server.ConnectionsList.Count; i++)
		{
			if (filter(server.ConnectionsList[i]))
			{
				closing.Add(server.ConnectionsList[i]);
			}
		}
		for (int i = 0; i < closing.Count; i++)
		{
			// What it still sends until it's gone doesn't count anymore.
			closing[i].Reference = null;
			closing[i].Socket?.Close(code);
		}
	}

	private static bool IsLockedOut(string group)
	{
		return failedLogins.TryGetValue(group, out var tries) && tries.until > DateTime.UtcNow && tries.count >= MaxFailedLogins;
	}

	private static void CountFailedLogin(string group)
	{
		var now = DateTime.UtcNow;
		if (failedLogins.Count > 10_000)
		{
			failedLogins.Clear();
		}
		var count = failedLogins.TryGetValue(group, out var tries) && tries.until > now ? tries.count : 0;
		failedLogins[group] = (count + 1, now + _failedLoginsLast);
	}

	private static bool IsExpired(Device device)
	{
		return Epoch.Current - device.LastUsed > DeviceDays * SecondsInDay;
	}

	/// <summary>The Steam ID a browser signed in with, or null.</summary>
	private static string FindDevice(string key, out Device device)
	{
		foreach (var (steamId, known) in devices)
		{
			device = known.Find(x => x.Key == key);
			if (device != null)
			{
				return IsExpired(device) ? null : steamId;
			}
		}
		device = null;
		return null;
	}

	private static void AddDevice(string steamId, string key, string name)
	{
		// A browser belongs to whoever signed in on it last.
		foreach (var others in devices.Values)
		{
			others.RemoveAll(x => x.Key == key || IsExpired(x));
		}
		if (!devices.TryGetValue(steamId, out var known))
		{
			devices[steamId] = known = [];
		}
		while (known.Count >= MaxDevices)
		{
			known.Remove(known.OrderBy(x => x.LastUsed).First());
		}
		known.Add(new() { Key = key, Name = name, Added = Epoch.Current, LastUsed = Epoch.Current });
		SaveDevices();
	}

	private static void LoadDevices()
	{
		devices = [];
		var file = Defines.GetWebPanelDevicesFile();
		if (!File.Exists(file))
		{
			return;
		}
		try
		{
			devices = JsonConvert.DeserializeObject<Dictionary<string, List<Device>>>(File.ReadAllText(file)) ?? [];
		}
		catch (Exception ex)
		{
			Logger.Error("Couldn't read who is signed in to the Control Panel, so everyone has to sign in with Steam again", ex);
			return;
		}
		// Someone who got removed in the file and is added again later starts over.
		foreach (var steamId in devices.Keys.Where(x => devices[x] == null || FindAccount(x) == null).ToArray())
		{
			devices.Remove(steamId);
		}
	}

	private static void SaveDevices()
	{
		File.WriteAllText(Defines.GetWebPanelDevicesFile(), JsonConvert.SerializeObject(devices, Formatting.Indented));
	}
}
