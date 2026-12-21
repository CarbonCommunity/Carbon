using System.Globalization;

namespace Carbon.RconCli;

internal sealed class RconOptions
{
	public string Host { get; set; } = "127.0.0.1";
	public int Port { get; set; } = 28016;
	public double TimeoutSeconds { get; set; } = 3;
	public string Password { get; set; } = string.Empty;
	public string Name { get; set; } = "carbon-lifecycle-benchmark";
	public string Command { get; set; } = string.Empty;
}

internal static class Program
{
	public static async Task<int> Main(string[] args)
	{
		var options = new RconOptions();
		for (var i = 0; i < args.Length; i++)
		{
			var argument = args[i];
			if (argument is "--help" or "-h")
			{
				PrintUsage(Console.Out);
				return 0;
			}

			if (argument is not ("--host" or "--port" or "--timeout" or "--password" or "--name" or "--command"))
			{
				Console.Error.WriteLine($"Unknown argument: {argument}");
				PrintUsage(Console.Error);
				return 2;
			}

			if (i + 1 >= args.Length)
			{
				Console.Error.WriteLine($"Missing value for {argument}.");
				PrintUsage(Console.Error);
				return 2;
			}

			var value = args[++i];
			switch (argument)
			{
				case "--host":
					options.Host = value;
					break;
				case "--port":
					if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
					{
						Console.Error.WriteLine("--port must be an integer between 1 and 65535.");
						return 2;
					}
					options.Port = port;
					break;
				case "--timeout":
					if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var timeout) || !double.IsFinite(timeout) || timeout <= 0)
					{
						Console.Error.WriteLine("--timeout must be a positive number.");
						return 2;
					}
					options.TimeoutSeconds = timeout;
					break;
				case "--password":
					options.Password = value;
					break;
				case "--name":
					options.Name = value;
					break;
				case "--command":
					options.Command = value;
					break;
				default:
					Console.Error.WriteLine($"Unknown argument: {argument}");
					PrintUsage(Console.Error);
					return 2;
			}
		}

		if (string.IsNullOrWhiteSpace(options.Command))
		{
			Console.Error.WriteLine("--command is required.");
			PrintUsage(Console.Error);
			return 2;
		}

		return await RconCommandRunner.RunAsync(options, Console.Out, Console.Error);
	}

	private static void PrintUsage(TextWriter writer)
	{
		writer.WriteLine("Usage: Carbon.RconCli [options] --command <command>");
		writer.WriteLine("  --host <host>       RCON host (default: 127.0.0.1)");
		writer.WriteLine("  --port <port>       RCON port (default: 28016)");
		writer.WriteLine("  --timeout <seconds> Command timeout (default: 3)");
		writer.WriteLine("  --password <value>  RCON password");
		writer.WriteLine("  --name <value>      RCON client name");
		writer.WriteLine("  --command <value>   RCON command to execute");
	}
}
