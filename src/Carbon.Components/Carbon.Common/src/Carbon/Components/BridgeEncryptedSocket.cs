using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Fleck;

namespace Carbon.Components;

/// <summary>
/// A connection to the server's own port that is encrypted like the ones through the relay, because the port itself is plain ws://.
/// It only becomes a connection of the <see cref="BridgeServer"/> once both sides can encrypt. Nothing readable is taken after that or before.
/// </summary>
internal sealed class BridgeEncryptedSocket : IWebSocketConnection
{
	private const ushort CloseBroken = 4000;
	private const ushort CloseTooSlow = 4031;
	/// <summary>The terrain of a big map alone is 33 MB.</summary>
	private const long MaxQueued = 128 * 1024 * 1024;

	private static readonly TimeSpan _greetWithin = TimeSpan.FromSeconds(10);

	private readonly IWebSocketConnection _socket;
	private readonly BridgeRelayKey _key;
	private readonly Func<IWebSocketConnection, bool> _accept;
	private readonly BridgeCipher _cipher = new();
	private readonly ConcurrentQueue<MemoryBuffer> _outgoing = new();
	private long _queued;
	private int _isSending;
	private int _isEnded;
	private volatile bool _isOpen;
	private volatile int _maxIncoming;

	/// <param name="accept">Gets this once it's encrypted. False refuses it.</param>
	/// <param name="signsInLater">It can only take small messages until <see cref="SignedIn"/>.</param>
	public BridgeEncryptedSocket(IWebSocketConnection socket, BridgeRelayKey key, Func<IWebSocketConnection, bool> accept, bool signsInLater)
	{
		_maxIncoming = signsInLater ? BridgeCipher.MaxBeforeSignIn : BridgeCipher.MaxIncoming;
		_socket = socket;
		_key = key;
		_accept = accept;
		socket.OnBinary = Receive;
		socket.OnMessage = _ => Close(CloseBroken);
		socket.OnClose = Ended;
		socket.OnError = e => OnError?.Invoke(e);
		Task.Delay(_greetWithin).ContinueWith(_ =>
		{
			if (!_cipher.IsReady)
			{
				Close(CloseBroken);
			}
		});
	}

	private void Receive(Span<byte> data)
	{
		if (_isEnded != 0)
		{
			return;
		}
		try
		{
			if (!_cipher.IsReady)
			{
				Greet(data);
			}
			else if (_cipher.Decrypt(data.ToArray(), _maxIncoming) is { } message)
			{
				OnBinary?.Invoke(message);
			}
		}
		catch (Exception)
		{
			// Anyone can send anything here, so it isn't worth a line in the console.
			Close(CloseBroken);
		}
	}

	public void SignedIn()
	{
		_maxIncoming = BridgeCipher.MaxIncoming;
	}

	private void Greet(Span<byte> data)
	{
		if (data.Length != 1 + BridgeRelayKey.PublicKeySize || data[0] != BridgeCipher.Version)
		{
			throw new InvalidDataException();
		}
		var answer = _cipher.Meet(_key, data[1..].ToArray());
		_socket.Send(new MemoryBuffer(answer, answer.Length, false));
		// Whoever accepts it can already send, so it has to be open before.
		_isOpen = true;
		if (!_accept(this))
		{
			_isOpen = false;
			Close(CloseBroken);
			return;
		}
		OnOpen?.Invoke();
	}

	/// <summary>Encrypts away from the server's frame, one message after the other: the counter has to be in the order things arrive.</summary>
	private void SendAll()
	{
		do
		{
			try
			{
				while (_outgoing.TryDequeue(out var data))
				{
					try
					{
						for (int at = 0; (at == 0 || at < data.Length) && _isOpen; at += BridgeCipher.MaxPart)
						{
							_socket.Send(_cipher.Encrypt(data, at));
						}
					}
					finally
					{
						Interlocked.Add(ref _queued, -data.Length);
						Release(data);
					}
				}
			}
			catch (Exception)
			{
				// It went away while this was sending.
				Close(CloseBroken);
			}
			Volatile.Write(ref _isSending, 0);
		}
		// Something can have come in right before that.
		while (!_outgoing.IsEmpty && Interlocked.Exchange(ref _isSending, 1) == 0);
	}

	private void Ended()
	{
		if (Interlocked.Exchange(ref _isEnded, 1) != 0)
		{
			return;
		}
		var wasOpen = _isOpen;
		_isOpen = false;
		if (wasOpen)
		{
			OnClose?.Invoke();
		}
	}

	public Action OnOpen { get; set; }
	public Action OnClose { get; set; }
	public Action<string> OnMessage { get; set; }
	public BinaryDataHandler OnBinary { get; set; }
	public BinaryDataHandler OnPing { get; set; }
	public BinaryDataHandler OnPong { get; set; }
	public Action<Exception> OnError { get; set; }
	public IWebSocketConnectionInfo ConnectionInfo => _socket.ConnectionInfo;
	public bool IsAvailable => _isOpen && _socket.IsAvailable;
	public int MaxPendingSends
	{
		get => _socket.MaxPendingSends;
		set => _socket.MaxPendingSends = value;
	}

	public void Send(MemoryBuffer message)
	{
		Send(default, message);
	}

	public void Send(ReadOnlySpan<byte> prefix, MemoryBuffer message)
	{
		if (_isOpen)
		{
			Enqueue(BridgeCipher.Copy(prefix, message));
		}
		message.Dispose();
	}

	/// <inheritdoc cref="BridgeConnection.SendShared"/>
	public void SendShared(byte[] message)
	{
		if (_isOpen)
		{
			Enqueue(new MemoryBuffer(message, message.Length, false));
		}
	}

	private void Enqueue(MemoryBuffer data)
	{
		if (Interlocked.Add(ref _queued, data.Length) > MaxQueued)
		{
			Release(data);
			Close(CloseTooSlow);
			return;
		}
		_outgoing.Enqueue(data);
		if (Interlocked.Exchange(ref _isSending, 1) == 0)
		{
			Task.Run(SendAll);
		}
	}

	/// <summary>Shared messages stay as they are, others need them too.</summary>
	private static void Release(MemoryBuffer data)
	{
		if (data._fromPool)
		{
			BridgeCipher.Release(data);
		}
	}

	public void Send(string message)
	{
		throw new NotSupportedException("Bridge only sends binary messages");
	}

	public void SendPing(MemoryBuffer message)
	{
		_socket.SendPing(message);
	}

	public void SendPong(MemoryBuffer message)
	{
		_socket.SendPong(message);
	}

	public void Close()
	{
		Close(1000);
	}

	public void Close(ushort code)
	{
		_socket.Close(code);
		Ended();
	}
}
