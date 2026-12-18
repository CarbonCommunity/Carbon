// Requires: Tests

global using TestAssert = Carbon.Test.Integrations.Test.Assert;

namespace Carbon.Plugins;

[Info("TestConflict", "Carbon Community LTD", "1.0.0")]
public partial class TestsConflict : VanillaPlugin
{ 
	private object ConflictTest(TestAssert test)
	{
		test.Log("ConflictTest was fired (False) [TestConflict]");
		Tests.Hooks.hasFired = true;
		return false;
	} 
}
