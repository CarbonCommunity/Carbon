using Carbon.Test;
using Oxide.Game.Rust.Cui;

namespace Carbon.Plugins;

public partial class Tests
{
	public class Compiler
	{
		[Integrations.Test.Assert]
		public void source_lines(Integrations.Test.Assert test)
		{
			var line = CallerLine();
			test.IsTrue(line == 13, $"CallerLineNumber returned {line}");
		}

		private static int CallerLine([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;
	}
}
