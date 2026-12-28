using System.Collections.Concurrent;
using System.Net.WebSockets;
using Facepunch;
using Facepunch.Rcon;
using Fleck;
using Network;

namespace Carbon.Components;

/// <summary>
/// A self-managing bridge system dedicated to allow server owners and plugin developers communicate between the server network, directly.
/// It uses Rust's network reading/writing with the only difference being, this allows you to communicate with one or multiple servers at once.
/// </summary>
public static class Bridge
{
	/// <summary>
	/// Opens the connection to a local or external Bridge server. The other server must have a Bridge.Server initialized. Think of it RCon but not really.
	/// </summary>
	/// <param name="ip">Bridge localhost or external IP address</param>
	/// <param name="port">Bridge server port</param>
	/// <param name="password">Bridge server password</param>
	/// <param name="messages">Bridge messages set of channels</param>
	/// <param name="maxBufferSize">Bridge maximum buffer size. Expand or lower if you know what you're doing, depending on the types of data sizes you work with.</param>
	/// <returns></returns>
	public static async ValueTask<BridgeClient> StartClient(string ip, int port, string password, BridgeMessages messages, int maxBufferSize = 8192)
	{
		return await new BridgeClient().Connect(ip, port, password, messages, maxBufferSize);
	}
}

/// <summary>
/// Meant to be overriden to handle custom logic. Use BridgeRead.Connection.Send to respond back using BridgeWrite.
/// </summary>
public abstract class BridgeMessages
{
	public virtual bool ShouldPool => true;

	protected abstract void OnRpc(BridgeRead read);
	protected abstract void OnCommand(BridgeRead read);
	protected abstract void OnCustom(BridgeRead read);
	protected abstract void OnUnhandled(BridgeRead read);

	public void HandleChannelRead(BridgeRead read)
	{
		switch (read.BridgeMessage())
		{
			case Channels.Rpc:
				OnRpc(read);
				break;
			case Channels.Command:
				OnCommand(read);
				break;
			case Channels.Custom:
				OnCustom(read);
				break;
			default:
				OnUnhandled(read);
				break;
		}
	}

	public enum Channels
	{
		Rpc,
		Command,
		Custom
	}
}

/// <summary>
/// A default message set for the bridge events and channels.
/// </summary>
public class DefaultBridgeMessages : BridgeMessages
{
	protected override void OnRpc(BridgeRead read)
	{
	}

	protected override void OnCommand(BridgeRead read)
	{
	}

	protected override void OnCustom(BridgeRead read)
	{
	}

	protected override void OnUnhandled(BridgeRead read)
	{
	}
}

public struct BridgeServerInfo
{
	public int port;
	public string ip;
	public string password;
	public string context;
	public BridgeMessages messages;
	public int maxConnections;
	public int maxConnectionsPerIp;
	/// <summary>Connects out to a relay with this key, next to the port or instead of it when the port is 0.</summary>
	public BridgeRelayKey relay;
	public string relayAddress;
	/// <summary>Whoever connects to the port has to encrypt, with this key as the server's. Null leaves it plain.</summary>
	public BridgeRelayKey encryption;
}

/// <summary>
/// At its core, it uses Fleck (AKA Facepunch RCon's listener). It's entirely independent to Rust's RCon system, it just uses the core components at base (connection and memory management, etc.).
/// </summary>
public abstract class BridgeServer
{
	/// <summary>Null when it runs without a port of its own.</summary>
	public Listener Listener;
	/// <summary>Null when it doesn't use a relay.</summary>
	public BridgeRelay Relay;
	public Action<BridgeConnection> OnNewConnection;
	public Action<BridgeConnection> OnClosedConnection;
	public BridgeMessages Messages;
	public readonly Dictionary<int, BridgeConnection> Connections = [];
	public readonly ListHashSet<BridgeConnection> ConnectionsList = [];

	private const int MaxEventsPerFrame = 100;
	/// <summary>Messages of one connection that can wait for the server's frame. Only so many are taken out per frame, so more would fill the memory.</summary>
	private const int MaxWaiting = 10_000;
	private const long MaxWaitingBytes = 64 * 1024 * 1024;
	/// <summary>All that someone can send before they are signed in, which takes two messages.</summary>
	private const int MaxFromStranger = 20;
	private const long MaxBytesFromStranger = 64 * 1024;
	private const ushort CloseTooMuch = 4031;

	private readonly ConcurrentQueue<Action> _bridgeEvents = new();
	private Coroutine _routine;
	private string _context;
	private string _password;
	private int _nextConnectionId;
	private bool _isConnected;

	public void Start(BridgeServerInfo serverInfo)
	{
		_context = serverInfo.context;
		if (!OnPasswordValidate(serverInfo.password))
		{
			return;
		}

		SetMessages(serverInfo.messages);

		_password = Vault.ApplyReplacement(serverInfo.password) ?? serverInfo.password;
		if (Vault.IsReplacement(_password))
		{
			Logger.Warn($"Carbon.Bridge didn't start ({_context}): its password is the name of something that isn't in the vault, and the name isn't a secret");
			return;
		}
		if (serverInfo.port != 0 || serverInfo.relay == null)
		{
			StartListener(serverInfo);
		}
		if (serverInfo.relay != null)
		{
			Relay = new BridgeRelay(serverInfo.relayAddress, serverInfo.relay, AcceptSocket, UsesPassword, SignsInLater);
			Relay.Start();
		}
		if (Listener == null && Relay == null)
		{
			Shutdown();
			return;
		}
		LogStarted(serverInfo);
		_isConnected = true;
		OnServerConnected();
	}
	private void LogStarted(BridgeServerInfo serverInfo)
	{
		var port = Listener != null ? $" on port {serverInfo.port}" : null;
		var relay = Relay != null ? $" through {serverInfo.relayAddress}" : null;
		var key = serverInfo.relay ?? serverInfo.encryption;
		var id = key != null ? $", server ID: {key.Id}" : null;
		Logger.Log($"Started Carbon.Bridge{port}{(port != null && relay != null ? " and" : null)}{relay} ({_context}){id}");
	}
	private void StartListener(BridgeServerInfo serverInfo)
	{
		var listener = Listener = new Listener();
		if (!string.IsNullOrEmpty(serverInfo.ip))
		{
			listener.Address = serverInfo.ip;
		}

		listener.Password = _password;
		listener.Port = serverInfo.port;
		try
		{
			listener.Start(serverInfo.maxConnections, serverInfo.maxConnectionsPerIp);
			listener.server._config = socket =>
			{
				if (serverInfo.encryption != null && !MayBePlain(socket))
				{
					_ = new BridgeEncryptedSocket(socket, serverInfo.encryption, AcceptSocket, SignsInLater);
					return;
				}
				if (!AcceptSocket(socket))
				{
					socket.Close();
				}
			};
		}
		catch(Exception ex)
		{
			Logger.Error($"Failed to start Carbon.Bridge on port {serverInfo.port} ({_context})", ex);
			listener.Shutdown();
			Listener = null;
		}
	}
	/// <summary>
	/// Takes a socket in, from the port or the relay. Returns false when its password isn't right.
	/// </summary>
	private bool AcceptSocket(IWebSocketConnection socket)
	{
		if (!OnSocketValidate(socket))
		{
			return false;
		}

		var id = Interlocked.Increment(ref _nextConnectionId);
		var bridgeConnection = Pool.Get<BridgeConnection>().Init(id, socket, Messages);
		socket.OnOpen = () =>
		{
			_bridgeEvents.Enqueue(() => OnOpenSocket(socket, bridgeConnection));
		};
		socket.OnClose = () =>
		{
			_bridgeEvents.Enqueue(() => OnCloseSocket(id, bridgeConnection));
		};
		// Messages of one socket come in one after the other, only the server's frame counts down at the same time.
		var fromStranger = 0;
		var bytesFromStranger = 0L;
		var waiting = 0;
		var waitingBytes = 0L;
		socket.OnBinary += data =>
		{
			var length = data.Length;
			var isTooMuch = IsStranger(bridgeConnection)
				? ++fromStranger > MaxFromStranger || (bytesFromStranger += length) > MaxBytesFromStranger
				: Volatile.Read(ref waiting) >= MaxWaiting || Interlocked.Read(ref waitingBytes) + length > MaxWaitingBytes;
			if (isTooMuch)
			{
				socket.Close(CloseTooMuch);
				return;
			}
			Interlocked.Increment(ref waiting);
			Interlocked.Add(ref waitingBytes, length);

			var stream = Pool.Get<BufferStream>().Initialize();
			stream._buffer = BufferStream.RentBuffer(data.Length);
			stream._length = data.Length;
			stream._isBufferOwned = true;
			data.CopyTo(stream._buffer);

			_bridgeEvents.Enqueue(() =>
			{
				Interlocked.Decrement(ref waiting);
				Interlocked.Add(ref waitingBytes, -length);
				OnBinarySocket(id, bridgeConnection, stream);
			});
		};
		socket.OnError = e =>
		{
			Logger.Error("Socket failure", e);
		};
		return true;
	}
	public void Shutdown()
	{
		while (_bridgeEvents.TryDequeue(out var bridgeEvent))
		{
			try { bridgeEvent(); }
			catch (Exception ex) { Logger.Error("Bridge shutdown drain failure", ex); }
		}

		using var connections = Pool.Get<PooledList<BridgeConnection>>();
		for (int i = 0; i < ConnectionsList.Count; i++)
		{
			connections.Add(ConnectionsList[i]);
		}
		for (int i = 0; i < connections.Count; i++)
		{
			connections[i]?.Socket?.Close();
		}
		Connections.Clear();
		ConnectionsList.Clear();
		if (Listener != null)
		{
			Logger.Log($"Stopped Carbon.Bridge on port {Listener.Port} ({_context})");
		}
		Listener?.Shutdown();
		Listener = null;
		Relay?.Dispose();
		Relay = null;
		OnNewConnection = null;
		OnClosedConnection = null;
		Messages = null;
		_isConnected = false;
		OnServerDisconnected();
	}

	public bool IsConnected()
	{
		return _isConnected && (Listener != null || Relay != null);
	}

	public virtual void OnServerConnected()
	{
		_routine = Facepunch.Application.Controller.StartCoroutine(RunEventRoutine());
	}
	public virtual void OnServerDisconnected()
	{
		if (_routine != null)
		{
			Facepunch.Application.Controller.StopCoroutine(_routine);
			_routine = null;
		}
	}
	public virtual bool OnPasswordValidate(string password)
	{
		return !string.IsNullOrWhiteSpace(password) && password is not ("unset" or "password");
	}
	/// <summary>If panels can send a password through the relay.</summary>
	public virtual bool UsesPassword => true;
	/// <summary>If panels can come through the relay without a password. Whoever does has to prove who they are afterwards.</summary>
	public virtual bool SignsInLater => false;
	/// <summary>Sockets that get in without encryption on a server that has it.</summary>
	protected virtual bool MayBePlain(IWebSocketConnection socket)
	{
		return false;
	}
	/// <summary>If whoever is behind it still has to prove who they are. They can only send a little until then. Not called on the main thread.</summary>
	protected virtual bool IsStranger(BridgeConnection connection)
	{
		return false;
	}
	public virtual bool OnSocketValidate(IWebSocketConnection socket)
	{
		return socket.ConnectionInfo.Path == $"/{_password}";
	}
	public abstract void OnBridgeConnection(BridgeConnection connection);
	public abstract void OnBridgeDisconnection(BridgeConnection connection);

	private IEnumerator RunEventRoutine()
	{
		while (true)
		{
			var processed = 0;
			while (processed < MaxEventsPerFrame && _bridgeEvents.TryDequeue(out var bridgeEvent))
			{
				try
				{
					bridgeEvent();
				}
				catch (Exception ex)
				{
					Logger.Error("Bridge event failure", ex);
				}
				processed++;
			}
			yield return null;
		}
	}

	private void OnOpenSocket(IWebSocketConnection socket, BridgeConnection bridgeConnection)
	{
		Listener?.clients.Add(bridgeConnection.Id, new RconConnection(socket, bridgeConnection.Id));
		Connections[bridgeConnection.Id] = bridgeConnection;
		ConnectionsList.Add(bridgeConnection);
		OnNewConnection?.Invoke(bridgeConnection);
		OnBridgeConnection(bridgeConnection);
	}
	/// <summary>Connections are pooled, so one that closed can be someone else's by the time a message of the old one arrives here.</summary>
	private bool IsCurrent(int id, BridgeConnection bridgeConnection)
	{
		return Connections.TryGetValue(id, out var current) && current == bridgeConnection && bridgeConnection.Id == id;
	}

	private void OnCloseSocket(int id, BridgeConnection bridgeConnection)
	{
		Listener?.clients.Remove(id);
		if (IsCurrent(id, bridgeConnection))
		{
			OnBridgeDisconnection(bridgeConnection);
			OnClosedConnection?.Invoke(bridgeConnection);
			Connections.Remove(bridgeConnection.Id);
			ConnectionsList.Remove(bridgeConnection);
			Pool.Free(ref bridgeConnection);
		}
	}
	private void OnBinarySocket(int id, BridgeConnection bridgeConnection, BufferStream buffer)
	{
		if (!IsCurrent(id, bridgeConnection) || buffer.Length < sizeof(BridgeMessages.Channels))
		{
			Pool.Free(ref buffer);
			return;
		}
		var read = BridgeRead.Rent(buffer, bridgeConnection);
		try
		{
			Messages.HandleChannelRead(read);
		}
		catch (Exception ex)
		{
			Logger.Error("Carbon.Bridge.OnBinarySocket failure", ex);
		}

		if (Messages.ShouldPool)
		{
			BridgeRead.Return(ref read);
		}
	}

	public void SetMessages(BridgeMessages messages)
	{
		Messages = messages ?? new DefaultBridgeMessages();
		for(int i = 0; i < ConnectionsList.Count; i++)
		{
			ConnectionsList[i].Messages = Messages;
		}
	}
}

/// <summary>
/// A simple client websocket connector. Designed to connect to BridgeServer infrastructure and easily understand/communicate Bridge messages back and forth.
/// </summary>
public sealed class BridgeClient
{
	public ClientWebSocket Socket;
	public CancellationTokenSource CancellationToken;
	public BridgeMessages Messages;
	public int MaxBufferSize;

	public async ValueTask<BridgeClient> Connect(string ip, int port, string password, BridgeMessages messages, int maxBufferSize = 8192)
	{
		MaxBufferSize = maxBufferSize;
		Messages = messages;
		Socket = new ClientWebSocket();
		CancellationToken = new CancellationTokenSource();

		try
		{
			await Socket.ConnectAsync(new Uri($"ws://{ip}:{port}/{Vault.ApplyReplacement(password) ?? password}"), CancellationToken.Token);

			_ = Task.Run(async () => await ReceiveLoop());
		}
		catch (Exception ex)
		{
			Logger.Error($"Carbon.Bridge Client connection attempt to '{ip}:{port}' failed", ex);
		}

		return this;
	}

	public async ValueTask Send(BridgeWrite write)
	{
		// The array is from a pool and longer than the message. What comes after it is left over from something else.
		var (buffer, length) = write.GetBuffer();
		await Socket.SendAsync(new ArraySegment<byte>(buffer, 0, length), WebSocketMessageType.Binary, true, CancellationToken.Token);
	}

	public async ValueTask Disconnect()
	{
		await Socket?.CloseAsync(WebSocketCloseStatus.NormalClosure, "Shutdown", CancellationToken.Token)!;

		CancellationToken.Cancel();
		CancellationToken = null;
		Socket?.Dispose();
		Socket = null;
	}

	private async ValueTask ReceiveLoop()
	{
		while (Socket.State == WebSocketState.Open && !CancellationToken.IsCancellationRequested)
		{
			var stream = Pool.Get<BufferStream>().Initialize();
			stream._isBufferOwned = true;
			stream._buffer = BufferStream.RentBuffer(MaxBufferSize);
			stream._length = 0;
			stream._position = 0;
			try
			{
				var result = (WebSocketReceiveResult)null;
				var length = 0;
				var isTooBig = false;
				do
				{
					if (length == stream._buffer.Length)
					{
						isTooBig = true;
						length = 0;
					}
					result = await Socket.ReceiveAsync(new ArraySegment<byte>(stream._buffer, length, stream._buffer.Length - length), CancellationToken.Token);
					length += result.Count;
				}
				while (!result.EndOfMessage);

				if (isTooBig)
				{
					Pool.Free(ref stream);
					Logger.Error($"Carbon.Bridge Client left out a message that is bigger than its buffer of {MaxBufferSize} bytes. StartClient can make it bigger");
					continue;
				}
				stream._length = length;

				switch (result.MessageType)
				{
					case WebSocketMessageType.Binary:
						var read = BridgeRead.Rent(stream);
						try
						{
							Messages.HandleChannelRead(read);
						}
						catch (Exception ex)
						{
							Logger.Error("Carbon.Bridge.ReceiveLoop[OnRead] failure", ex);
						}

						if (Messages.ShouldPool)
						{
							BridgeRead.Return(ref read);
						}
						break;

					case WebSocketMessageType.Close:
						Pool.Free(ref stream);
						await Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server closed", CancellationToken.Token);
						break;

					default:
						Pool.Free(ref stream);
						break;
				}
			}
			catch (Exception ex)
			{
				Pool.Free(ref stream);
				Logger.Error("Carbon.Bridge.ReceiveLoop failure", ex);
			}
		}

		await Disconnect();
	}
}

/// <summary>
/// Base Bridge.Server connection. It uses pooling as connections can turn on and off frequently so we're reusing memory up in here. Use BridgeConnection.Send to respond back to the other Bridge server.
/// </summary>
public sealed class BridgeConnection : Pool.IPooled
{
	public int Id;
	public IWebSocketConnection Socket;
	public BridgeMessages Messages;
	public object Reference;

	public BridgeConnection Init(int id, IWebSocketConnection connection, BridgeMessages messages)
	{
		this.Id = id;
		this.Socket = connection;
		this.Messages = messages;
		return this;
	}

	public void Send(BridgeWrite write)
	{
		if (Socket == null || write == null || !Socket.IsAvailable)
		{
			return;
		}
		try
		{
			Socket.Send(write.GetMemory());
		}
		catch (Exception ex)
		{
			Logger.Error("BridgeConnection.Send failure", ex);
		}
	}

	/// <summary>
	/// Sends a whole message, channel included, without copying it on this thread. It can go to others at the same time and again later,
	/// so nothing may change it anymore. For large ones, where a copy would hold up the server's frame and give the garbage collector work.
	/// </summary>
	public void SendShared(byte[] message)
	{
		var socket = Socket;
		if (socket == null || message == null || !socket.IsAvailable)
		{
			return;
		}
		switch (socket)
		{
			case BridgeEncryptedSocket encrypted:
				encrypted.SendShared(message);
				break;
			case BridgeRelay.Panel panel:
				panel.SendShared(message);
				break;
			default:
				System.Threading.Tasks.Task.Run(() =>
				{
					try
					{
						socket.Send(new MemoryBuffer(message, message.Length, false));
					}
					catch (Exception ex)
					{
						Logger.Error("BridgeConnection.SendShared failure", ex);
					}
				});
				break;
		}
	}

	public void EnterPool()
	{
		Id = 0;
		Messages = null;
		Socket = null;
		Reference = null;
	}
	public void LeavePool()
	{

	}
}

/// <summary>
/// A small wrapper of Rust's NetRead. Use BridgeRead.Rent and BridgeRead.Return to properly initialize it.
/// </summary>
public sealed class BridgeRead : NetRead
{
	public BridgeConnection Connection;

	public static BridgeRead Rent(BufferStream stream, BridgeConnection conn = null)
	{
		var read = Pool.Get<BridgeRead>();
		read.Init(stream, conn);
		return read;
	}

	public static void Return(ref BridgeRead read)
	{
		if (read.stream != null)
		{
			var stream = read.stream;
			Pool.Free(ref stream);
			read.stream = null;
		}
		Pool.Free(ref read);
	}

	public void Init(BufferStream stream, BridgeConnection conn = null)
	{
		this.stream = stream;
		this.Connection = conn;
	}

	public BridgeMessages.Channels PeekBridgeMessage() => Peek<BridgeMessages.Channels>();

	public BridgeMessages.Channels BridgeMessage() => (BridgeMessages.Channels)Int32();

	public new void EnterPool()
	{
		Connection = null;
		base.EnterPool();
	}
}

/// <summary>
/// A small wrapper of Rust's NetWrite. Use BridgeWrite.Rent and BridgeWrite.Return to properly initialize it.
/// </summary>
public sealed class BridgeWrite : NetWrite
{
	public static BridgeWrite Rent()
	{
		var write = Pool.Get<BridgeWrite>();
		write.Start(Net.sv);
		return write;
	}

	public static void Return(ref BridgeWrite write)
	{
		Pool.Free(ref write);
	}

	public MemoryBuffer GetMemory(bool fromPool = false)
	{
		var buffer = GetBuffer();
		return new MemoryBuffer(buffer.Buffer, buffer.Length, fromPool);
	}

	public void BridgeMessage(BridgeMessages.Channels message)
	{
		Int32((int)message);
	}
}

public struct BridgeWriter : IDisposable
{
	public BridgeWrite write;

	public static BridgeWriter Begin()
	{
		BridgeWriter writer = default;
		writer.write = BridgeWrite.Rent();
		return writer;
	}

	public void Dispose()
	{
		if (write != null)
		{
			BridgeWrite.Return(ref write);
		}
	}
}
