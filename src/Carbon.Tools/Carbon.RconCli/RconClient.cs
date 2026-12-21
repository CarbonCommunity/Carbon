using System.Net.WebSockets;
using System.Text.Json;

namespace Carbon.RconCli;

internal static class RconCommandRunner
{
	public static async Task<int> RunAsync(RconOptions options, TextWriter output, TextWriter error)
	{
		try
		{
			var message = await RconClient.SendAsync(options, CancellationToken.None);
			if (!string.IsNullOrEmpty(message))
			{
				output.WriteLine(message);
			}
			return 0;
		}
		catch (RconConnectionClosedException)
		{
			if (string.Equals(options.Command.Trim(), "quit", StringComparison.OrdinalIgnoreCase))
			{
				return 0;
			}

			error.WriteLine("RCON connection closed before a response was received.");
			return 1;
		}
		catch (RconConnectionFailedException exception)
		{
			error.WriteLine("RCON connection failed: " + exception.Message);
			return 1;
		}
		catch (RconCommandException exception)
		{
			error.WriteLine(exception.Message);
			return 1;
		}
		catch (JsonException exception)
		{
			error.WriteLine("Invalid RCON response: " + exception.Message);
			return 1;
		}
		catch (OperationCanceledException)
		{
			error.WriteLine($"RCON command timed out after {options.TimeoutSeconds:0.###} seconds.");
			return 1;
		}
		catch (Exception exception) when (exception is WebSocketException or IOException or HttpRequestException or UriFormatException)
		{
			error.WriteLine($"RCON connection failed: {exception.Message}");
			return 1;
		}
	}
}

internal sealed class RconConnectionClosedException : Exception
{
	public RconConnectionClosedException(string message, Exception? innerException = null)
		: base(message, innerException)
	{
	}
}

internal sealed class RconConnectionFailedException : Exception
{
	public RconConnectionFailedException(string message, Exception? innerException = null)
		: base(message, innerException)
	{
	}
}

internal sealed class RconCommandException : Exception
{
	public RconCommandException(string message)
		: base(message)
	{
	}
}

internal static class RconClient
{
	private const int Identifier = 1;

	public static async Task<string> SendAsync(RconOptions options, CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
		var token = timeout.Token;

		Exception? lastConnectionError = null;
		foreach (var path in GetConnectionPaths(options.Password))
		{
			using var socket = new ClientWebSocket();
			try
			{
				await socket.ConnectAsync(BuildUri(options.Host, options.Port, path), token).ConfigureAwait(false);
			}
			catch (Exception exception) when (path != "/" && exception is WebSocketException or HttpRequestException && !token.IsCancellationRequested)
			{
				lastConnectionError = exception;
				continue;
			}

			try
			{
				return await ExchangeAsync(socket, options, token).ConfigureAwait(false);
			}
			finally
			{
				await CloseQuietlyAsync(socket).ConfigureAwait(false);
			}
		}

		throw new RconConnectionFailedException(
			lastConnectionError == null
				? "unable to connect to the RCON endpoint"
				: "unable to connect to the RCON endpoint: " + lastConnectionError.Message,
			lastConnectionError);
	}

	private static IEnumerable<string> GetConnectionPaths(string password)
	{
		if (string.IsNullOrEmpty(password))
		{
			yield return "/";
			yield break;
		}

		yield return "/" + Uri.EscapeDataString(password);
		yield return "/";
	}

	private static Uri BuildUri(string host, int port, string path)
	{
		return new UriBuilder(Uri.UriSchemeWs, host, port)
		{
			Path = path
		}.Uri;
	}

	private static async Task<string> ExchangeAsync(ClientWebSocket socket, RconOptions options, CancellationToken cancellationToken)
	{
		var request = JsonSerializer.SerializeToUtf8Bytes(new
		{
			Identifier,
			Message = options.Command,
			Name = options.Name
		});
		await socket.SendAsync(request, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);

		var buffer = new byte[4096];
		using var message = new MemoryStream();
		while (true)
		{
			message.SetLength(0);
			WebSocketReceiveResult result;
			try
			{
				do
				{
					result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
					if (result.MessageType == WebSocketMessageType.Close)
					{
						throw new RconConnectionClosedException("server closed the connection");
					}
					if (result.MessageType is WebSocketMessageType.Text or WebSocketMessageType.Binary)
					{
						message.Write(buffer, 0, result.Count);
					}
				}
				while (!result.EndOfMessage);
			}
			catch (WebSocketException exception)
			{
				throw new RconConnectionClosedException("connection lost while waiting for a response", exception);
			}

			if (result.MessageType is not (WebSocketMessageType.Text or WebSocketMessageType.Binary))
			{
				continue;
			}

			using var document = JsonDocument.Parse(message.ToArray());
			var root = document.RootElement;
			if (!TryGetIdentifier(root, out var identifier) || identifier != Identifier)
			{
				continue;
			}

			var response = GetString(root, "Message") ?? GetString(root, "message") ?? string.Empty;
			var type = GetString(root, "Type");
			if (string.Equals(type, "Error", StringComparison.OrdinalIgnoreCase))
			{
				throw new RconCommandException(response.Length == 0 ? "RCON command failed." : response);
			}

			return response;
		}
	}

	private static bool TryGetIdentifier(JsonElement root, out int identifier)
	{
		identifier = 0;
		if (!root.TryGetProperty("Identifier", out var value))
		{
			return false;
		}

		return value.ValueKind switch
		{
			JsonValueKind.Number => value.TryGetInt32(out identifier),
			JsonValueKind.String => int.TryParse(value.GetString(), out identifier),
			_ => false
		};
	}

	private static string? GetString(JsonElement root, string propertyName)
	{
		if (root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String)
		{
			return value.GetString();
		}

		return null;
	}

	private static async Task CloseQuietlyAsync(ClientWebSocket socket)
	{
		if (socket.State != WebSocketState.Open)
		{
			return;
		}

		using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
		try
		{
			await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
		}
	}
}
