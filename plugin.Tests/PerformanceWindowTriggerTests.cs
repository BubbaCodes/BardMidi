using Xunit;

namespace BardMidi.Tests;

public sealed class PerformanceWindowTriggerTests
{
    [Fact]
    public void OpensOnEquippingAndSwitchingButDoesNotReopenEveryFrame()
    {
        var trigger = new PerformanceWindowTrigger();
        Assert.False(trigger.Observe(true, 0));
        Assert.True(trigger.Observe(true, 1));
        Assert.False(trigger.Observe(true, 1));
        Assert.True(trigger.Observe(true, 7));
        Assert.False(trigger.Observe(true, 7));
        Assert.False(trigger.Observe(true, 0));
        Assert.True(trigger.Observe(true, 7));
    }

    [Fact]
    public void NonBardAndLogoutDoNotOpenAndResetTheInstrumentTransition()
    {
        var trigger = new PerformanceWindowTrigger();
        Assert.False(trigger.Observe(false, 1));
        Assert.True(trigger.Observe(true, 1));
        Assert.False(trigger.Observe(false, 1));
        Assert.True(trigger.Observe(true, 1));
    }
}
