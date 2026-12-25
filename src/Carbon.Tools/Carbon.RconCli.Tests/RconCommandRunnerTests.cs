using Xunit;

namespace Carbon.RconCli.Tests;

public sealed class RconCommandRunnerTests
{
	[Fact]
	public async Task CommandUsesPasswordPathAndReturnsMessage()
	{
		await using var server = new FakeRconServer(async connection =>
		{
			Assert.Equal("/s3cret", connection.Path);
			await connection.AcceptWebSocketAsync();
			var (identifier, message) = await connection.ReceiveCommandAsync();
			Assert.Equal("avgfps", message);
			await connection.SendJsonAsync(0, "[server] noise");
			await connection.SendJsonAsync(identifier, "57.5");
			return false;
		});

		var output = new StringWriter();
		var error = new StringWriter();
		var exitCode = await RconCommandRunner.RunAsync(Options(server.Port, "s3cret", "avgfps"), output, error);

		Assert.Equal(0, exitCode);
		Assert.Equal("57.5", output.ToString().Trim());
		Assert.Equal(string.Empty, error.ToString());
	}

	[Fact]
	public async Task QuitSucceedsWhenServerClosesConnection()
	{
		await using var server = new FakeRconServer(async connection =>
		{
			Assert.Equal("/s3cret", connection.Path);
			await connection.AcceptWebSocketAsync();
			var (identifier, message) = await connection.ReceiveCommandAsync();
			Assert.Equal("quit", message);
			return false;
		});

		var output = new StringWriter();
		var error = new StringWriter();
		var exitCode = await RconCommandRunner.RunAsync(Options(server.Port, "s3cret", "quit"), output, error);

		Assert.Equal(0, exitCode);
		Assert.Equal(string.Empty, error.ToString());
	}

	[Fact]
	public async Task FallsBackToRootPathWhenPasswordPathIsRejected()
	{
		await using var server = new FakeRconServer(async connection =>
		{
			if (connection.Index == 0)
			{
				Assert.Equal("/s3cret", connection.Path);
				await connection.RejectAsync();
				return true;
			}

			Assert.Equal("/", connection.Path);
			await connection.AcceptWebSocketAsync();
			var (identifier, _) = await connection.ReceiveCommandAsync();
			await connection.SendJsonAsync(identifier, "ok");
			return false;
		});

		var output = new StringWriter();
		var error = new StringWriter();
		var exitCode = await RconCommandRunner.RunAsync(Options(server.Port, "s3cret", "server.save"), output, error);

		Assert.Equal(0, exitCode);
		Assert.Equal("ok", output.ToString().Trim());
		Assert.Equal(string.Empty, error.ToString());
	}

	[Fact]
	public async Task QuitFailsWhenConnectionIsRejected()
	{
		await using var server = new FakeRconServer(async connection =>
		{
			await connection.RejectAsync("403 Forbidden");
			return connection.Index == 0;
		});

		var output = new StringWriter();
		var error = new StringWriter();
		var exitCode = await RconCommandRunner.RunAsync(Options(server.Port, "s3cret", "quit"), output, error);

		Assert.Equal(1, exitCode);
		Assert.Contains("connection failed", error.ToString(), StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task ErrorResponseReturnsFailure()
	{
		await using var server = new FakeRconServer(async connection =>
		{
			await connection.AcceptWebSocketAsync();
			var (identifier, _) = await connection.ReceiveCommandAsync();
			await connection.SendJsonAsync(identifier, "Command not found", "Error");
			return false;
		});

		var output = new StringWriter();
		var error = new StringWriter();
		var exitCode = await RconCommandRunner.RunAsync(Options(server.Port, "s3cret", "missing"), output, error);

		Assert.Equal(1, exitCode);
		Assert.Equal(string.Empty, output.ToString());
		Assert.Contains("Command not found", error.ToString());
	}

	[Fact]
	public async Task InvalidJsonResponseReturnsFailure()
	{
		await using var server = new FakeRconServer(async connection =>
		{
			await connection.AcceptWebSocketAsync();
			await connection.ReceiveCommandAsync();
			await connection.SendTextAsync("not-json");
			return false;
		});

		var output = new StringWriter();
		var error = new StringWriter();
		var exitCode = await RconCommandRunner.RunAsync(Options(server.Port, "s3cret", "avgfps"), output, error);

		Assert.Equal(1, exitCode);
		Assert.Equal(string.Empty, output.ToString());
		Assert.Contains("invalid RCON response", error.ToString(), StringComparison.OrdinalIgnoreCase);
	}

	private static RconOptions Options(int port, string password, string command)
	{
		return new RconOptions
		{
			Host = "127.0.0.1",
			Port = port,
			TimeoutSeconds = 2,
			Password = password,
			Command = command
		};
	}
}
