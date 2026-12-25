using revit_mcp_plugin.Core;
using TUnit.Assertions;
using TUnit.Core;

namespace PluginCore.Tests;

public class DrainBarrierCallbacksTests
{
    [Test]
    public async Task FailedRequest_ReleasesWhenNoRequestIsPending()
    {
        var callbacks = new DrainBarrierCallbacks();
        callbacks.Enqueue(() => { });
        await Assert.That(callbacks.RequestFailed().Length).IsEqualTo(1);
    }

    [Test]
    public async Task FailedRequest_DoesNotReleaseAnAcceptedPendingBarrier()
    {
        var callbacks = new DrainBarrierCallbacks();
        callbacks.Enqueue(() => { });
        callbacks.RequestAccepted();
        callbacks.Enqueue(() => { });
        await Assert.That(callbacks.RequestFailed().Length).IsEqualTo(0);
        callbacks.Executed();
        await Assert.That(callbacks.Complete().Length).IsEqualTo(2);
    }

    [Test]
    public async Task Deactivation_ReleasesQueuedCallbacks()
    {
        var callbacks = new DrainBarrierCallbacks();
        callbacks.Enqueue(() => { });
        callbacks.RequestAccepted();
        await Assert.That(callbacks.Deactivate().Length).IsEqualTo(1);
    }
}
