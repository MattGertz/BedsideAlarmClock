namespace BedsideAlarmClock.Noise;

internal sealed class NoisePlaybackState
{
    private bool enabled;
    private bool hasFocus;
    private bool alarmActive;

    public bool ShouldPlay => enabled && hasFocus && !alarmActive;

    public void Start(bool alarmIsActive)
    {
        enabled = true;
        alarmActive = alarmIsActive;
        hasFocus = false;
    }

    public void Stop()
    {
        enabled = false;
        hasFocus = false;
    }

    public void SetFocus(bool value) => hasFocus = value;

    public void SetAlarmActive(bool value) => alarmActive = value;
}
