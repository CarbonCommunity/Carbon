using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace Carbon.FerriteLifecycle.Tests;

public sealed partial class GeneratorTests
{
	[Fact]
	public static void BasicGeneratedSourceMatchesGoldenSnapshot()
	{
		AssertMatchesGoldenSnapshot("BasicComponent.cs", "LifecycleTables.Basic.g.cs");
	}

	[Fact]
	public static void AdvancedGeneratedSourceMatchesGoldenSnapshot()
	{
		AssertMatchesGoldenSnapshot("AdvancedComponent.cs", "LifecycleTables.Advanced.g.cs");
	}

	private static void AssertMatchesGoldenSnapshot(string fixtureFile, string snapshotFile)
	{
		var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFile);
		var snapshotPath = Path.Combine(AppContext.BaseDirectory, "Snapshots", snapshotFile);
		var source = File.ReadAllText(fixturePath);
		var (_, generatedSource, _) = Build(source);
		var actual = NormalizeLineEndings(generatedSource);

		if (Environment.GetEnvironmentVariable("FERRITE_LIFECYCLE_UPDATE_SNAPSHOTS") == "1")
		{
			var sourceRoot = Path.GetDirectoryName(GetSourceFilePath())!;
			var sourceSnapshot = Path.Combine(sourceRoot, "Snapshots", snapshotFile);
			Directory.CreateDirectory(Path.GetDirectoryName(sourceSnapshot)!);
			File.WriteAllText(sourceSnapshot, actual, new UTF8Encoding(false));
			return;
		}

		Assert.True(File.Exists(snapshotPath), $"Golden snapshot not found: {snapshotPath}");
		var expected = NormalizeLineEndings(File.ReadAllText(snapshotPath));
		if (string.Equals(expected, actual, StringComparison.Ordinal))
		{
			return;
		}

		Assert.Fail($"Generated source does not match snapshot '{snapshotFile}'.\n{BuildLineDiff(expected, actual)}");
	}

	private static string NormalizeLineEndings(string value)
	{
		return value.Replace("\r\n", "\n").Replace('\r', '\n');
	}

	private static string BuildLineDiff(string expected, string actual)
	{
		var expectedLines = expected.Split('\n');
		var actualLines = actual.Split('\n');
		var max = Math.Max(expectedLines.Length, actualLines.Length);
		var builder = new StringBuilder();
		builder.AppendLine("--- snapshot");
		builder.AppendLine("+++ generated");
		var differences = 0;
		for (var i = 0; i < max; i++)
		{
			var expectedLine = i < expectedLines.Length ? expectedLines[i] : null;
			var actualLine = i < actualLines.Length ? actualLines[i] : null;
			if (string.Equals(expectedLine, actualLine, StringComparison.Ordinal))
			{
				continue;
			}

			differences++;
			if (differences > 80)
			{
				continue;
			}

			builder.Append("@@ line ").Append(i + 1).AppendLine(" @@");
			if (expectedLine != null)
			{
				builder.Append('-').AppendLine(expectedLine);
			}
			if (actualLine != null)
			{
				builder.Append('+').AppendLine(actualLine);
			}
		}

		if (differences > 80)
		{
			builder.Append("... ").Append(differences - 80).AppendLine(" more differing lines omitted");
		}

		return builder.ToString();
	}

	private static string GetSourceFilePath([CallerFilePath] string path = "")
	{
		return path;
	}
}
