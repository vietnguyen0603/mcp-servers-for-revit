using System.Net;
using revit_mcp_plugin.Core;
using TUnit.Assertions;
using TUnit.Core;

namespace PluginCore.Tests;

public class PortBindingTests
{
    [Test]
    public async Task Candidates_WrapThePreferredRangeAndPutExternalPreferredFirst()
    {
        await Assert.That(string.Join(",", PortBinding.GetCandidates(8087))).IsEqualTo("8087,8088,8089,8080,8081,8082,8083,8084,8085,8086");
        await Assert.That(string.Join(",", PortBinding.GetCandidates(9000))).IsEqualTo("9000,8080,8081,8082,8083,8084,8085,8086,8087,8088,8089");
    }

    [Test]
    public async Task Bind_UsesAnExclusiveRealSocketAndFallsBack()
    {
        var occupied = PortBinding.Bind(new[] { 0 }, IPAddress.Loopback, out int occupiedPort);
        try
        {
            var fallback = PortBinding.Bind(new[] { occupiedPort, 0 }, IPAddress.Loopback, out int actualPort);
            try
            {
                await Assert.That(actualPort).IsNotEqualTo(occupiedPort);
                await Assert.That(fallback.Server.ExclusiveAddressUse).IsTrue();
            }
            finally { fallback.Stop(); }
        }
        finally { occupied.Stop(); }
    }
}
