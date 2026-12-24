using Writure.Core.Layout;
using Xunit;

namespace Writure.Tests;

public sealed class LayoutRefreshGateTests
{
    [Fact]
    public void NewEditsInvalidateRunningResultAndCoalesceRequests()
    {
        var gate = new LayoutRefreshGate();
        gate.Invalidate();
        var first = gate.Request()!.Value;
        Assert.True(gate.IsRunning);
        Assert.True(gate.IsLatest(first));
        gate.Invalidate();
        Assert.False(gate.IsLatest(first));
        Assert.Null(gate.Request());
        Assert.Null(gate.Request());
        Assert.True(gate.Finish());
        var latest = gate.Request()!.Value;
        Assert.True(gate.IsLatest(latest));
        Assert.False(gate.Finish());
        Assert.False(gate.IsRunning);
    }

    [Fact]
    public void InvalidationCancelsQueuedWorkUntilNewDebounceOrReopen()
    {
        var gate = new LayoutRefreshGate();
        var first = gate.Request()!.Value;
        Assert.Null(gate.Request());
        gate.Invalidate();
        Assert.False(gate.Finish());
        Assert.False(gate.IsLatest(first));
        var second = gate.Request()!.Value;
        Assert.True(gate.IsLatest(second));
        Assert.False(gate.Finish());
    }
}
