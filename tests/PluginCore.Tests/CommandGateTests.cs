using System.Collections.Concurrent;
using revit_mcp_plugin.Core;
using TUnit.Assertions;
using TUnit.Core;

namespace PluginCore.Tests;

public class CommandGateTests
{
    [Test]
    public async Task Gate_SerializesInQueueOrder()
    {
        var gate = new CommandGate();
        gate.Start();
        var order = new ConcurrentQueue<int>();
        var first = Task.Run(() => Enter(gate, 1, order, 100));
        await Task.Delay(15);
        var second = Task.Run(() => Enter(gate, 2, order, 20));
        await Task.Delay(15);
        var third = Task.Run(() => Enter(gate, 3, order, 5));
        await Task.WhenAll(first, second, third);
        await Assert.That(string.Join(",", order)).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task Gate_DropsDisconnectedAndExpiredWaiters()
    {
        var gate = new CommandGate();
        gate.Start();
        await Assert.That(gate.Acquire(() => false, 100, out _)).IsEqualTo(CommandGateAcquireResult.Disconnected);
        await Assert.That(gate.Acquire(() => true, 100, out var held)).IsEqualTo(CommandGateAcquireResult.Acquired);
        var expired = await Task.Run(() => gate.Acquire(() => true, 30, out _));
        held.Dispose();
        await Assert.That(expired).IsEqualTo(CommandGateAcquireResult.Expired);
    }

    [Test]
    public async Task Gate_RemainsHeldWhileDrainingAndReleasesOnce()
    {
        var gate = new CommandGate();
        gate.Start();
        await Assert.That(gate.IsDraining).IsFalse();
        gate.Acquire(() => true, 100, out var first);
        Action finishDrain = null;
        first.Drain(callback => finishDrain = callback);
        await Assert.That(gate.IsBusy).IsTrue();
        await Assert.That(gate.IsDraining).IsTrue();
        var waiting = Task.Run(() =>
        {
            var result = gate.Acquire(() => true, 500, out var lease);
            return result == CommandGateAcquireResult.Acquired ? lease : null;
        });
        await Task.Delay(50);
        await Assert.That(waiting.IsCompleted).IsFalse();
        finishDrain();
        var second = await waiting;
        await Assert.That(second).IsNotNull();
        await Assert.That(gate.IsDraining).IsFalse();
        finishDrain();
        await Assert.That(gate.IsBusy).IsTrue();
        second.Dispose();
        await Assert.That(gate.IsBusy).IsFalse();
    }

    private static void Enter(CommandGate gate, int value, ConcurrentQueue<int> order, int delay)
    {
        if (gate.Acquire(() => true, 1000, out var lease) != CommandGateAcquireResult.Acquired)
            throw new InvalidOperationException();
        using (lease)
        {
            order.Enqueue(value);
            Thread.Sleep(delay);
        }
    }
}
