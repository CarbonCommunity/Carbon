using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fleck;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.EC;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;

namespace Carbon.Components;

/// <summary>
/// The key a server proves itself with. Its ID is made from the public half, so nobody else can take the ID and a panel can tell it reached the right server.
/// </summary>
public sealed class BridgeRelayKey
{
	internal const int PublicKeySize = 65;
	internal const int SignatureSize = 64;

	private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
	private static readonly X9ECParameters _curve = CustomNamedCurves.GetByName("P-256");
	private static readonly ECDomainParameters _domain = new(_curve.Curve, _curve.G, _curve.N, _curve.H);
	private static readonly SecureRandom _random = new();

	private readonly ECPrivateKeyParameters _private;

	/// <summary>What the panel asks for: 32 letters and digits.</summary>
	public string Id { get; }

	internal byte[] PublicKey { get; }

	/// <param name="key">The text <see cref="Create"/> gave.</param>
	public BridgeRelayKey(string key)
	{
		_private = new ECPrivateKeyParameters(new BigInteger(1, Convert.FromBase64String(key)), _domain);
		PublicKey = GetPublicKey(_private);
		Id = GetId(PublicKey);
	}

	/// <summary>Makes a new key, as text to save.</summary>
	public static string Create()
	{
		return Convert.ToBase64String(BigIntegers.AsUnsignedByteArray(32, CreatePrivate().D));
	}

	/// <summary>32 random bytes as text, for the other side to sign.</summary>
	internal static string CreateNonce()
	{
		var bytes = new byte[32];
		_random.NextBytes(bytes);
		return ToText(bytes);
	}

	/// <summary>Base64 as it can be part of an address.</summary>
	internal static string ToText(byte[] data)
	{
		return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
	}

	private static byte[] FromText(string text)
	{
		return Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
	}

	internal string PublicKeyText => ToText(PublicKey);

	internal string SignText(string text)
	{
		return ToText(Sign(Encoding.ASCII.GetBytes(text)));
	}

	/// <summary>If the owner of a public key signed this text. False for anything that isn't a key or a signature.</summary>
	internal static bool VerifyText(string publicKey, string text, string signature)
	{
		try
		{
			var key = FromText(publicKey);
			var parts = FromText(signature);
			// The same key can be written in more than one way, and it's looked up by its text.
			if (key.Length != PublicKeySize || parts.Length != SignatureSize || ToText(key) != publicKey)
			{
				return false;
			}
			var verifier = new ECDsaSigner();
			verifier.Init(false, new ECPublicKeyParameters(_domain.Curve.DecodePoint(key), _domain));
			return verifier.VerifySignature(Hash(Encoding.ASCII.GetBytes(text)), new BigInteger(1, parts, 0, 32), new BigInteger(1, parts, 32, 32));
		}
		catch (Exception)
		{
			return false;
		}
	}

	internal static ECPrivateKeyParameters CreatePrivate()
	{
		var generator = new ECKeyPairGenerator();
		generator.Init(new ECKeyGenerationParameters(_domain, _random));
		return (ECPrivateKeyParameters)generator.GenerateKeyPair().Private;
	}

	internal static byte[] GetPublicKey(ECPrivateKeyParameters key)
	{
		return _domain.G.Multiply(key.D).Normalize().GetEncoded(false);
	}

	/// <summary>Throws when the other side's key isn't a point on the curve.</summary>
	internal static byte[] Agree(ECPrivateKeyParameters mine, byte[] theirs)
	{
		var agreement = new ECDHBasicAgreement();
		agreement.Init(mine);
		return BigIntegers.AsUnsignedByteArray(32, agreement.CalculateAgreement(new ECPublicKeyParameters(_domain.Curve.DecodePoint(theirs), _domain)));
	}

	internal static byte[] Hash(byte[] data)
	{
		var digest = new Sha256Digest();
		digest.BlockUpdate(data, 0, data.Length);
		var hash = new byte[digest.GetDigestSize()];
		digest.DoFinal(hash, 0);
		return hash;
	}

	internal byte[] Sign(byte[] data)
	{
		var signer = new ECDsaSigner(new HMacDsaKCalculator(new Sha256Digest()));
		signer.Init(true, _private);
		var signature = signer.GenerateSignature(Hash(data));
		var result = new byte[SignatureSize];
		BigIntegers.AsUnsignedByteArray(32, signature[0]).CopyTo(result, 0);
		BigIntegers.AsUnsignedByteArray(32, signature[1]).CopyTo(result, 32);
		return result;
	}

	private static string GetId(byte[] publicKey)
	{
		var hash = Hash(publicKey);
		var id = new StringBuilder(32);
		var value = 0;
		var bits = 0;
		for (int i = 0; i < 20; i++)
		{
			value = (value << 8) | hash[i];
			for (bits += 8; bits >= 5; bits -= 5)
			{
				id.Append(Alphabet[(value >> (bits - 5)) & 31]);
			}
			value &= (1 << bits) - 1;
		}
		return id.ToString();
	}
}

/// <summary>
/// Connects a <see cref="BridgeServer"/> out to a relay, so panels can reach it without an open port or a certificate.
/// Each panel becomes a socket on the server like any other. What goes through is encrypted between this and the panel, the relay can't read it.
/// The other two parts are in the Carbon.Documentation repository: relay/ and tools/server/relay.ts.
/// </summary>
public sealed class BridgeRelay : IDisposable
{
	private const byte FrameOpen = 1;
	private const byte FrameData = 2;
	private const byte FrameClose = 3;
	private const byte FrameReady = 4;
	/// <summary>Only in the queue here, it isn't sent as a frame.</summary>
	private const byte FramePing = 255;
	private const int FrameHeader = 5;

	private const int CloseWrongPassword = 4003;
	private const int CloseTooManyTries = 4030;
	private const int CloseTooSlow = 4031;
	private const int CloseBroken = 4000;
	private const int CloseReplaced = 4009;
	private const int CloseNeedsSteam = WebControlPanel.CloseNeedsSteam;

	private const int MaxPart = 256 * 1024;
	private const int MaxIncoming = 8 * 1024 * 1024;
	private const int MaxFrame = 300 * 1024 + FrameHeader;
	/// <summary>The terrain of a big map alone is 33 MB.</summary>
	private const long MaxQueuedPerPanel = 128 * 1024 * 1024;
	private const long MaxQueued = 512 * 1024 * 1024;
	private const int MaxWrongPasswords = 10;
	/// <summary>More than the relay lets through.</summary>
	private const int MaxWaiting = 64;

	private static readonly TimeSpan _pingEvery = TimeSpan.FromSeconds(45);
	private static readonly TimeSpan _deadAfter = TimeSpan.FromSeconds(110);
	private static readonly TimeSpan _passwordWithin = TimeSpan.FromSeconds(10);
	/// <summary>The server asks Steam in that time.</summary>
	private static readonly TimeSpan _signInWithin = TimeSpan.FromSeconds(35);
	private static readonly TimeSpan _wrongPasswordsLast = TimeSpan.FromMinutes(10);

	private readonly string _url;
	private readonly BridgeRelayKey _key;
	private readonly Func<IWebSocketConnection, bool> _accept;
	private readonly bool _usesPassword;
	private readonly CancellationTokenSource _stop = new();
	/// <summary>Wrong passwords by address. Only touched by the loop that receives.</summary>
	private readonly Dictionary<string, (int count, DateTime until)> _wrongPasswords = [];
	private volatile Session _session;

	public string Id => _key.Id;

	/// <summary>If the relay knows this server right now.</summary>
	public bool IsConnected => _session?.IsReady ?? false;

	/// <param name="accept">Gets a socket for every panel, with the password as its path. False refuses it.</param>
	/// <param name="usesPassword">False when panels connect without one and sign in afterwards.</param>
	public BridgeRelay(string address, BridgeRelayKey key, Func<IWebSocketConnection, bool> accept, bool usesPassword = true)
	{
		_usesPassword = usesPassword;
		_key = key;
		_accept = accept;
		_url = $"{address.TrimEnd('/')}/server/{key.Id}";
	}

	public void Start()
	{
		Task.Run(Run);
	}

	public void Dispose()
	{
		_stop.Cancel();
		_session?.CloseAll();
	}

	private async Task Run()
	{
		var failures = 0;
		var isWarned = false;
		while (!_stop.IsCancellationRequested)
		{
			var session = new Session(this);
			var started = DateTime.UtcNow;
			Exception error = null;
			try
			{
				_session = session;
				await session.Run(_stop.Token);
			}
			catch (Exception ex)
			{
				error = ex;
			}
			session.CloseAll();
			if (_stop.IsCancellationRequested)
			{
				return;
			}

			if (session.WasReady)
			{
				isWarned = false;
			}
			failures = session.WasReady && DateTime.UtcNow - started > TimeSpan.FromMinutes(1) ? 0 : failures + 1;
			var delay = TimeSpan.FromSeconds(Math.Min(60, 5 * failures) + new System.Random().NextDouble() * 5);
			if (session.CloseCode == CloseReplaced)
			{
				delay = TimeSpan.FromMinutes(5);
				Logger.Warn($"Another server connected to the relay with the ID {Id}. Two servers can't share a key: empty Relay.Key in one's config.webpanel.json and restart it. Trying again in 5 minutes");
			}
			else if (!isWarned)
			{
				isWarned = true;
				Logger.Warn($"Lost the relay, trying again until it works: {error?.GetBaseException().Message ?? session.CloseReason ?? "it closed the connection"}");
			}

			try { await Task.Delay(delay, _stop.Token); }
			catch (OperationCanceledException) { return; }
		}
	}

	private bool IsLockedOut(string address)
	{
		if (!_wrongPasswords.TryGetValue(address, out var tries))
		{
			return false;
		}
		if (tries.until > DateTime.UtcNow)
		{
			return tries.count >= MaxWrongPasswords;
		}
		_wrongPasswords.Remove(address);
		return false;
	}

	private void CountWrongPassword(string address, IPAddress ip)
	{
		if (_wrongPasswords.Count > 10_000)
		{
			_wrongPasswords.Clear();
		}
		_wrongPasswords.TryGetValue(address, out var tries);
		if (tries.count + 1 == MaxWrongPasswords)
		{
			Logger.Warn($"{MaxWrongPasswords} wrong passwords for the Control Panel came through the relay from {ip}. It has to wait 10 minutes");
		}
		_wrongPasswords[address] = (tries.count + 1, DateTime.UtcNow + _wrongPasswordsLast);
	}

	/// <summary>People get a whole /64 of IPv6 addresses, so those count as one.</summary>
	internal static string GroupOf(IPAddress address)
	{
		var bytes = address.GetAddressBytes();
		return bytes.Length == 16 ? BitConverter.ToString(bytes, 0, 8) : address.ToString();
	}

	private static byte[] Join(params byte[][] parts)
	{
		var result = new byte[parts.Sum(x => x.Length)];
		var at = 0;
		foreach (var part in parts)
		{
			part.CopyTo(result, at);
			at += part.Length;
		}
		return result;
	}

	/// <summary>One connection to the relay, until it breaks.</summary>
	internal sealed class Session(BridgeRelay relay)
	{
		private readonly ClientWebSocket _socket = new();
		private readonly ConcurrentDictionary<uint, Panel> _panels = new();
		private readonly ConcurrentQueue<(byte type, Panel panel, uint number, byte[] body)> _outgoing = new();
		private readonly SemaphoreSlim _hasOutgoing = new(0);
		private long _queued;
		private long _lastHeard = DateTime.UtcNow.Ticks;
		private volatile bool _isDone;

		public BridgeRelay Relay => relay;
		public bool IsReady => WasReady && !_isDone;
		public bool WasReady { get; private set; }
		public int CloseCode => (int)(_socket.CloseStatus ?? 0);
		public string CloseReason => _socket.CloseStatusDescription;

		public async Task Run(CancellationToken stop)
		{
			using var ours = CancellationTokenSource.CreateLinkedTokenSource(stop);
			Task[] running = [];
			try
			{
				ours.CancelAfter(TimeSpan.FromSeconds(30));
				await Connect(ours.Token);
				var buffer = new byte[MaxFrame];

				var nonce = await Receive(buffer, ours.Token);
				if (nonce is not { Length: 32 })
				{
					throw new InvalidDataException("it doesn't answer like a relay");
				}
				var proof = relay._key.Sign(Join(Encoding.ASCII.GetBytes($"carbon-relay-1 connect {relay.Id} "), nonce));
				await _socket.SendAsync(new ArraySegment<byte>(Join(relay._key.PublicKey, proof)), WebSocketMessageType.Binary, true, ours.Token);
				if (await Receive(buffer, ours.Token) is not { Length: 1 })
				{
					throw new InvalidDataException(CloseReason ?? "it refused the server's key");
				}

				ours.CancelAfter(Timeout.InfiniteTimeSpan);
				WasReady = true;
				Logger.Log($"Connected to the relay. ID for the Control Panel: {relay.Id}");

				var receiving = ReceiveAll(buffer, ours.Token);
				running = [receiving, SendAll(ours.Token), Watch(ours.Token)];
				await await Task.WhenAny(running);
			}
			finally
			{
				_isDone = true;
				ours.Cancel();
				_socket.Abort();
				foreach (var task in running)
				{
					Forget(task);
				}
				// The receiving one has to be done before the panels are taken down.
				await Task.WhenAny(Task.WhenAll(running), Task.Delay(TimeSpan.FromSeconds(5)));
			}
		}

		/// <summary>Cancelling doesn't reach a TLS handshake that got stuck, so this stops waiting for it instead.</summary>
		private async Task Connect(CancellationToken stop)
		{
			var connecting = _socket.ConnectAsync(new Uri(relay._url), stop);
			if (await Task.WhenAny(connecting, Task.Delay(TimeSpan.FromSeconds(30), stop)) != connecting)
			{
				Forget(connecting);
				throw new TimeoutException("it didn't answer within 30 seconds");
			}
			await connecting;
		}

		/// <summary>The errors that come from giving up are no news, and would end up in the console when nobody looks at them.</summary>
		private static void Forget(Task task)
		{
			task.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
		}

		/// <summary>Null when the relay closed the connection. An empty array for text, which is only the answer to a ping.</summary>
		private async Task<byte[]> Receive(byte[] buffer, CancellationToken stop)
		{
			var length = 0;
			while (true)
			{
				var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), stop);
				Interlocked.Exchange(ref _lastHeard, DateTime.UtcNow.Ticks);
				if (result.MessageType == WebSocketMessageType.Close)
				{
					return null;
				}
				length += result.Count;
				if (result.EndOfMessage)
				{
					return result.MessageType == WebSocketMessageType.Text ? [] : buffer.AsSpan(0, length).ToArray();
				}
				if (length == buffer.Length)
				{
					throw new InvalidDataException("it sent a message that is too long");
				}
			}
		}

		private async Task ReceiveAll(byte[] buffer, CancellationToken stop)
		{
			while (await Receive(buffer, stop) is { } data)
			{
				if (data.Length < FrameHeader)
				{
					continue;
				}
				var number = BitConverter.ToUInt32(data, 1);
				var body = data.AsSpan(FrameHeader).ToArray();
				switch (data[0])
				{
					case FrameOpen:
						Open(number, Encoding.ASCII.GetString(body));
						break;

					case FrameData when _panels.TryGetValue(number, out var panel):
						try
						{
							panel.Receive(body);
						}
						catch (Exception)
						{
							// Anyone can send anything here, so it isn't worth a line in the console.
							panel.Close(CloseBroken);
						}
						break;

					case FrameClose when _panels.TryGetValue(number, out var panel):
						Remove(panel);
						break;
				}
			}
		}

		private void Open(uint number, string address)
		{
			if (!IPAddress.TryParse(address, out var ip))
			{
				ip = IPAddress.None;
			}
			var panel = new Panel(this, number, ip);
			if (relay.IsLockedOut(GroupOf(ip)))
			{
				Enqueue(FrameClose, panel, BitConverter.GetBytes((ushort)CloseTooManyTries));
				return;
			}
			if (_panels.Values.Count(x => !x.IsReady) >= MaxWaiting)
			{
				Enqueue(FrameClose, panel, BitConverter.GetBytes((ushort)CloseBroken));
				return;
			}
			_panels[number] = panel;
		}

		public void Remove(Panel panel)
		{
			if (_panels.TryRemove(panel.Number, out _))
			{
				panel.Ended();
			}
		}

		public void CloseAll()
		{
			_isDone = true;
			foreach (var panel in _panels.Values)
			{
				Remove(panel);
			}
		}

		/// <summary>Encrypting happens where it is sent, so a big answer doesn't hold up the server's frame. The body has to be a copy.</summary>
		public void Enqueue(byte type, Panel panel, byte[] body)
		{
			if (_isDone)
			{
				return;
			}
			if (type == FrameData && Interlocked.Add(ref panel.Queued, body.Length) > MaxQueuedPerPanel)
			{
				panel.Close(CloseTooSlow);
				return;
			}
			if (Interlocked.Add(ref _queued, body.Length) > MaxQueued)
			{
				_isDone = true;
				_socket.Abort();
				return;
			}
			_outgoing.Enqueue((type, panel, panel?.Number ?? 0, body));
			_hasOutgoing.Release();
		}

		private async Task SendAll(CancellationToken stop)
		{
			while (true)
			{
				await _hasOutgoing.WaitAsync(stop);
				if (!_outgoing.TryDequeue(out var item))
				{
					continue;
				}
				Interlocked.Add(ref _queued, -item.body.Length);

				if (item.type == FramePing)
				{
					await _socket.SendAsync(new ArraySegment<byte>(item.body), WebSocketMessageType.Text, true, stop);
				}
				else if (item.type != FrameData)
				{
					await SendFrame(item.type, item.number, item.body, stop);
				}
				else if (!item.panel.IsEncrypted)
				{
					await SendFrame(item.type, item.number, item.body, stop);
					item.panel.StartEncrypting();
				}
				else
				{
					Interlocked.Add(ref item.panel.Queued, -item.body.Length);
					for (int at = 0; (at == 0 || at < item.body.Length) && !item.panel.IsEnded; at += MaxPart)
					{
						await SendFrame(item.type, item.number, item.panel.Encrypt(item.body, at, Math.Min(MaxPart, item.body.Length - at)), stop);
					}
				}
			}
		}

		private Task SendFrame(byte type, uint number, byte[] body, CancellationToken stop)
		{
			return _socket.SendAsync(new ArraySegment<byte>(Join([type], BitConverter.GetBytes(number), body)), WebSocketMessageType.Binary, true, stop);
		}

		/// <summary>Notices a connection that died without saying so, and panels that never sign in.</summary>
		private async Task Watch(CancellationToken stop)
		{
			var ping = Encoding.ASCII.GetBytes("ping");
			var nextPing = DateTime.UtcNow + _pingEvery;
			while (true)
			{
				await Task.Delay(TimeSpan.FromSeconds(5), stop);
				var now = DateTime.UtcNow;
				if (now - new DateTime(Interlocked.Read(ref _lastHeard), DateTimeKind.Utc) > _deadAfter)
				{
					throw new TimeoutException("it stopped answering");
				}
				if (now >= nextPing)
				{
					nextPing = now + _pingEvery;
					Enqueue(FramePing, null, ping);
				}
				foreach (var panel in _panels.Values)
				{
					if (!panel.IsReady && now - panel.Since > (relay._usesPassword ? _passwordWithin : _signInWithin))
					{
						panel.Close(CloseBroken);
					}
				}
			}
		}
	}

	/// <summary>
	/// One panel, looking like a socket that connected to the server. How it starts:
	/// 1. The panel sends the version and a key made for this connection.
	/// 2. This sends the server's public key, its own key for this connection and a signature over both.
	/// 3. Both make the same two encryption keys from that, and everything after is AES-GCM with a counter as nonce.
	/// 4. Version 1 sends its password. Version 2 has none and signs in over the connection. From then on it is a normal connection.
	/// </summary>
	internal sealed class Panel(Session session, uint number, IPAddress address) : IWebSocketConnection, IWebSocketConnectionInfo
	{
		private const byte PasswordVersion = 1;
		private const byte Version = 2;

		private byte[] _incomingKey;
		private byte[] _outgoingKey;
		private ulong _incomingCount;
		private ulong _outgoingCount;
		private MemoryStream _parts;
		private volatile bool _isOpen;
		private volatile bool _isEnded;

		/// <summary>Bytes that wait to be sent to it.</summary>
		public long Queued;

		public uint Number => number;
		public bool IsEnded => _isEnded;
		/// <summary>If it's past the password or signed in.</summary>
		public bool IsReady { get; private set; }
		public DateTime Since { get; } = DateTime.UtcNow;
		/// <summary>Only for the loop that sends: the answer with this side's key goes out readable, everything after it doesn't.</summary>
		public bool IsEncrypted { get; private set; }

		public void StartEncrypting()
		{
			IsEncrypted = true;
		}

		public void Receive(byte[] data)
		{
			if (_isEnded)
			{
				return;
			}
			if (_incomingKey == null)
			{
				Greet(data);
				return;
			}

			var plain = Crypt(false, _incomingKey, _incomingCount++, data, 0, data.Length);
			var isLast = plain[0] == 1;
			if (!_isOpen)
			{
				if (!isLast || plain.Length > 1024)
				{
					throw new InvalidDataException();
				}
				LogIn(Encoding.UTF8.GetString(plain, 1, plain.Length - 1));
				return;
			}

			if (isLast && _parts == null)
			{
				OnBinary?.Invoke(plain.AsSpan(1));
				return;
			}
			_parts ??= new MemoryStream();
			_parts.Write(plain, 1, plain.Length - 1);
			if (_parts.Length > MaxIncoming)
			{
				throw new InvalidDataException();
			}
			if (isLast)
			{
				var whole = _parts.ToArray();
				_parts = null;
				OnBinary?.Invoke(whole);
			}
		}

		private void Greet(byte[] data)
		{
			if (data.Length != 1 + BridgeRelayKey.PublicKeySize || data[0] is not (PasswordVersion or Version))
			{
				throw new InvalidDataException();
			}
			var usesPassword = data[0] == PasswordVersion;
			if (usesPassword != session.Relay._usesPassword)
			{
				Close(usesPassword ? CloseNeedsSteam : CloseBroken);
				return;
			}
			var identity = session.Relay._key;
			var theirs = data.AsSpan(1).ToArray();
			var mine = BridgeRelayKey.CreatePrivate();
			var minePublic = BridgeRelayKey.GetPublicKey(mine);
			var transcript = Join(Encoding.ASCII.GetBytes("carbon-relay-1 session "), theirs, minePublic, identity.PublicKey);

			var generator = new HkdfBytesGenerator(new Sha256Digest());
			generator.Init(new HkdfParameters(BridgeRelayKey.Agree(mine, theirs), BridgeRelayKey.Hash(transcript), Encoding.ASCII.GetBytes("carbon-relay-1 keys")));
			var keys = new byte[64];
			generator.GenerateBytes(keys, 0, keys.Length);
			_outgoingKey = keys.AsSpan(32).ToArray();
			_incomingKey = keys.AsSpan(0, 32).ToArray();

			session.Enqueue(FrameData, this, Join(identity.PublicKey, minePublic, identity.Sign(transcript)));
			if (!usesPassword)
			{
				Path = "/";
				_isOpen = true;
				if (session.Relay._accept(this))
				{
					OnOpen?.Invoke();
				}
				else
				{
					_isOpen = false;
					Close(CloseBroken);
				}
			}
		}

		private void LogIn(string password)
		{
			var group = GroupOf(address);
			if (session.Relay.IsLockedOut(group))
			{
				Close(CloseTooManyTries);
				return;
			}
			Path = $"/{password}";
			// Whoever accepts it can already send, so it has to be open before.
			_isOpen = true;
			if (!session.Relay._accept(this))
			{
				_isOpen = false;
				session.Relay.CountWrongPassword(group, address);
				Close(CloseWrongPassword);
				return;
			}
			SignedIn();
			OnOpen?.Invoke();
		}

		/// <summary>The relay ends connections that wait for this when it needs their place.</summary>
		public void SignedIn()
		{
			IsReady = true;
			session.Enqueue(FrameReady, this, []);
		}

		/// <summary>Only for the loop that sends, which keeps the counter in the order things arrive.</summary>
		public byte[] Encrypt(byte[] data, int offset, int length)
		{
			var plain = new byte[length + 1];
			plain[0] = offset + length >= data.Length ? (byte)1 : (byte)0;
			Buffer.BlockCopy(data, offset, plain, 1, length);
			return Crypt(true, _outgoingKey, _outgoingCount++, plain, 0, plain.Length);
		}

		private static byte[] Crypt(bool isEncrypting, byte[] key, ulong count, byte[] data, int offset, int length)
		{
			var nonce = new byte[12];
			BitConverter.GetBytes(count).CopyTo(nonce, 4);
			var cipher = new GcmBlockCipher(new AesEngine());
			cipher.Init(isEncrypting, new AeadParameters(new KeyParameter(key), 128, nonce));
			var result = new byte[cipher.GetOutputSize(length)];
			var written = cipher.ProcessBytes(data, offset, length, result, 0);
			cipher.DoFinal(result, written);
			return result;
		}

		/// <summary>The relay doesn't know it anymore, or the connection to the relay is gone.</summary>
		public void Ended()
		{
			if (_isEnded)
			{
				return;
			}
			_isEnded = true;
			if (_isOpen)
			{
				_isOpen = false;
				OnClose?.Invoke();
			}
		}

		public void Close(int code)
		{
			if (_isEnded)
			{
				return;
			}
			session.Enqueue(FrameClose, this, BitConverter.GetBytes((ushort)code));
			session.Remove(this);
		}

		public Action OnOpen { get; set; }
		public Action OnClose { get; set; }
		public Action<string> OnMessage { get; set; }
		public BinaryDataHandler OnBinary { get; set; }
		public BinaryDataHandler OnPing { get; set; }
		public BinaryDataHandler OnPong { get; set; }
		public Action<Exception> OnError { get; set; }
		public IWebSocketConnectionInfo ConnectionInfo => this;
		public bool IsAvailable => _isOpen;
		public int MaxPendingSends { get; set; }

		public Guid Id { get; } = Guid.NewGuid();
		public string SubProtocol => string.Empty;
		public string Origin => string.Empty;
		public string Host => string.Empty;
		public string Path { get; private set; }
		public IPAddress ClientIpAddress => address;
		public int ClientPort => 0;

		public void Send(MemoryBuffer message)
		{
			Send(default, message);
		}

		public void Send(ReadOnlySpan<byte> prefix, MemoryBuffer message)
		{
			if (_isOpen)
			{
				var data = new byte[prefix.Length + message.Length];
				prefix.CopyTo(data);
				message.Data.AsSpan(0, message.Length).CopyTo(data.AsSpan(prefix.Length));
				session.Enqueue(FrameData, this, data);
			}
			message.Dispose();
		}

		public void Send(string message)
		{
			throw new NotSupportedException("Bridge only sends binary messages");
		}

		public void SendPing(MemoryBuffer message)
		{
			message.Dispose();
		}

		public void SendPong(MemoryBuffer message)
		{
			message.Dispose();
		}

		public void Close()
		{
			Close(1000);
		}

		public void Close(ushort code)
		{
			Close((int)code);
		}
	}
}
