using Newtonsoft.Json.Linq;
using revit_mcp_plugin.Core;
using TUnit.Assertions;
using TUnit.Core;

namespace PluginCore.Tests;

public class CommandTimeoutDetectorTests
{
    [Test]
    public async Task ModelTextMentioningTimeout_IsNotTimeout()
    {
        var result = new JObject { ["success"] = true, ["modelText"] = "The timeout parameter is 30 seconds." };
        await Assert.That(CommandTimeoutDetector.IsTimeout(result)).IsFalse();
    }

    [Test]
    public async Task FailedResultWithTimeoutMessage_IsTimeout()
    {
        var result = new JObject { ["Success"] = false, ["Message"] = "The request timed out." };
        await Assert.That(CommandTimeoutDetector.IsTimeout(result)).IsTrue();
    }
}
