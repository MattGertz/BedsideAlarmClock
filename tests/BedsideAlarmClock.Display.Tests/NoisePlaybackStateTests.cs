using BedsideAlarmClock.Noise;

namespace BedsideAlarmClock.Display.Tests;

public class NoisePlaybackStateTests
{
    [Fact]
    public void AlarmAndFocusBothGatePlayback()
    {
        var state = new NoisePlaybackState();
        state.Start(false);
        Assert.False(state.ShouldPlay);
        state.SetFocus(true);
        Assert.True(state.ShouldPlay);
        state.SetAlarmActive(true);
        Assert.False(state.ShouldPlay);
        state.SetFocus(false);
        state.SetAlarmActive(false);
        Assert.False(state.ShouldPlay);
        state.SetFocus(true);
        Assert.True(state.ShouldPlay);
    }

    [Fact]
    public void StoppingWhileAlarmIsActivePreventsResumption()
    {
        var state = new NoisePlaybackState();
        state.Start(true);
        state.SetFocus(true);
        Assert.False(state.ShouldPlay);
        state.Stop();
        state.SetAlarmActive(false);
        state.SetFocus(true);
        Assert.False(state.ShouldPlay);
    }
}
