using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Carbon.RconCli.Tests;

internal sealed class FakeRconServer : IAsyncDisposable
{
	private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

	private readonly TcpListener _listener;
	private readonly CancellationTokenSource _cancellation = new();
	private readonly Func<FakeRconConnection, Task<bool>> _handler;
	private readonly Task _acceptTask;

	public FakeRconServer(Func<FakeRconConnection, Task<bool>> handler)
	{
		_handler = handler;
		_listener = new TcpListener(IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_acceptTask = Task.Run(AcceptLoopAsync);
	}

	public int Port { get; }

	private async Task AcceptLoopAsync()
	{
		var index = 0;
		while (!_cancellation.IsCancellationRequested)
		{
			TcpClient client;
			try
			{
				client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			catch (ObjectDisposedException)
			{
				break;
			}
			catch (SocketException)
			{
				break;
			}

			using (client)
			{
				var stream = client.GetStream();
				var request = await ReadHandshakeRequestAsync(stream);
				var keepListening = await _handler(new FakeRconConnection(stream, request.Path, request.Key, index++));
				if (!keepListening)
				{
					break;
				}
			}
		}
	}

	public async ValueTask DisposeAsync()
	{
		_cancellation.Cancel();
		_listener.Stop();
		await _acceptTask.WaitAsync(TimeSpan.FromSeconds(5));
		_cancellation.Dispose();
	}

	private static async Task<(string Path, string Key)> ReadHandshakeRequestAsync(Stream stream)
	{
		var data = new List<byte>(1024);
		var buffer = new byte[1];
		while (true)
		{
			var read = await stream.ReadAsync(buffer);
			if (read == 0)
			{
				throw new IOException("Client closed during WebSocket handshake.");
			}
			data.Add(buffer[0]);
			var count = data.Count;
			if (count >= 4
			    && data[count - 4] == '\r'
			    && data[count - 3] == '\n'
			    && data[count - 2] == '\r'
			    && data[count - 1] == '\n')
			{
				break;
			}
		}

		var lines = Encoding.ASCII.GetString(data.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
		var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (requestLine.Length < 2 || !string.Equals(requestLine[0], "GET", StringComparison.Ordinal))
		{
			throw new InvalidOperationException("Invalid WebSocket request line: " + lines[0]);
		}

		var headers = lines.Skip(1)
			.Select(line => line.Split(':', 2))
			.Where(parts => parts.Length == 2)
			.ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim(), StringComparer.OrdinalIgnoreCase);
		if (!headers.TryGetValue("Sec-WebSocket-Key", out var key))
		{
			throw new InvalidOperationException("Sec-WebSocket-Key header is missing.");
		}

		return (requestLine[1], key);
	}

	public static string ComputeAccept(string key)
	{
		return Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
	}
}

internal sealed class FakeRconConnection
{
	private readonly Stream _stream;
	private readonly string _webSocketKey;

	public FakeRconConnection(Stream stream, string path, string webSocketKey, int index)
	{
		_stream = stream;
		Path = path;
		_webSocketKey = webSocketKey;
		Index = index;
	}

	public string Path { get; }
	public int Index { get; }

	public async Task AcceptWebSocketAsync()
	{
		var accept = FakeRconServer.ComputeAccept(_webSocketKey);
		var response = "HTTP/1.1 101 Switching Protocols\r\n" +
		               "Upgrade: websocket\r\n" +
		               "Connection: Upgrade\r\n" +
		               $"Sec-WebSocket-Accept: {accept}\r\n" +
		               "\r\n";
		await WriteAsciiAsync(response);
	}

	public async Task RejectAsync(string status = "404 Not Found")
	{
		await WriteAsciiAsync($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
	}

	public async Task<(int Identifier, string Message)> ReceiveCommandAsync()
	{
		var frame = await ReadFrameAsync();
		if (frame.Opcode != 1)
		{
			throw new InvalidOperationException($"Expected a text frame, got opcode {frame.Opcode}.");
		}

		using var document = JsonDocument.Parse(frame.Payload);
		var root = document.RootElement;
		return (root.GetProperty("Identifier").GetInt32(), root.GetProperty("Message").GetString() ?? string.Empty);
	}

	public Task SendJsonAsync(int identifier, string message, string type = "Generic")
	{
		return SendTextAsync(JsonSerializer.Serialize(new
		{
			Identifier = identifier,
			Message = message,
			Type = type
		}));
	}

	public async Task SendTextAsync(string text)
	{
		var payload = Encoding.UTF8.GetBytes(text);
		if (payload.Length >= 126)
		{
			throw new InvalidOperationException("Test payload is too large for a short WebSocket frame.");
		}

		var frame = new byte[payload.Length + 2];
		frame[0] = 0x81;
		frame[1] = (byte)payload.Length;
		payload.CopyTo(frame, 2);
		await _stream.WriteAsync(frame);
		await _stream.FlushAsync();
	}

	private async Task WriteAsciiAsync(string text)
	{
		await _stream.WriteAsync(Encoding.ASCII.GetBytes(text));
		await _stream.FlushAsync();
	}

	private async Task<(int Opcode, byte[] Payload)> ReadFrameAsync()
	{
		var header = new byte[2];
		await _stream.ReadExactlyAsync(header);
		var opcode = header[0] & 0x0F;
		var masked = (header[1] & 0x80) != 0;
		long length = header[1] & 0x7F;
		if (length == 126)
		{
			var extended = new byte[2];
			await _stream.ReadExactlyAsync(extended);
			length = BinaryPrimitives.ReadUInt16BigEndian(extended);
		}
		else if (length == 127)
		{
			var extended = new byte[8];
			await _stream.ReadExactlyAsync(extended);
			length = (long)BinaryPrimitives.ReadUInt64BigEndian(extended);
		}

		var mask = Array.Empty<byte>();
		if (masked)
		{
			mask = new byte[4];
			await _stream.ReadExactlyAsync(mask);
		}

		var payload = new byte[length];
		await _stream.ReadExactlyAsync(payload);
		if (masked)
		{
			for (var i = 0; i < payload.Length; i++)
			{
				payload[i] ^= mask[i & 3];
			}
		}

		return (opcode, payload);
	}
}
