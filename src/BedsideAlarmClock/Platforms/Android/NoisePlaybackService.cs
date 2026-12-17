using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using Android.Util;
using Android.Widget;
using BedsideAlarmClock.Noise;

namespace BedsideAlarmClock.Platforms.Android;

[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class NoisePlaybackService : Service, AudioManager.IOnAudioFocusChangeListener
{
    private const string Tag = "BedsideNoise";
    private const string ChannelId = "noise-playback";
    private const string StartAction = "bedside.noise.START";
    private const string StopAction = "bedside.noise.STOP";
    private const int NotificationId = 200;
    private readonly object sync = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly NoisePlaybackState playbackState = new();
    private AudioManager? audioManager;
    private AudioFocusRequestClass? focusRequest;
    private AudioTrack? track;
    private Handler? mainHandler;
    private PowerManager.WakeLock? wakeLock;
    private bool focusRequested;
    private bool started;
    private bool workerStarted;
    private bool closing;
    private int noiseType;
    private static NoisePlaybackService? current;

    internal static event Action? StateChanged;
    internal static bool IsEnabled => Volatile.Read(ref current) is { started: true, closing: false };

    public override IBinder? OnBind(Intent? intent) => null;

    internal static void Start(Context context)
    {
        using var intent = new Intent(context, typeof(NoisePlaybackService)).SetAction(StartAction);
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            context.StartForegroundService(intent);
        else
            context.StartService(intent);
    }

    internal static void Stop(Context context)
    {
        using var intent = new Intent(context, typeof(NoisePlaybackService));
        if (!context.StopService(intent))
            throw new InvalidOperationException("The noise service was not running.");
    }

    internal static void SetNoiseType(NoiseType type)
    {
        var service = Volatile.Read(ref current);
        if (service is not null)
            Volatile.Write(ref service.noiseType, (int)type);
    }

    internal static void AlarmStateChanged()
    {
        var service = Volatile.Read(ref current);
        if (service is null) return;
        try
        {
            lock (service.sync)
            {
                if (service.closing || !service.started) return;
                service.playbackState.SetAlarmActive(AlarmPlaybackService.Current is not null);
                if (AlarmPlaybackService.Current is not null)
                    service.ApplyVolumeLocked();
                else
                {
                    if (service.mainHandler?.Post(service.ResumeAfterAlarm) != true)
                        throw new InvalidOperationException("Could not resume noise after the alarm.");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(Tag, $"Could not silence noise for alarm: {ex}");
            lock (service.sync)
            {
                service.closing = true;
                service.playbackState.Stop();
                service.cancellation.Cancel();
            }
            try { service.track?.Pause(); }
            catch (Exception pauseError)
            {
                Log.Error(Tag, $"Could not pause noise player: {pauseError}");
                try { service.track?.Stop(); }
                catch (Exception stopError) { Log.Error(Tag, $"Could not stop noise player: {stopError}"); }
            }
            service.StopForError(ex);
        }
    }

    public override void OnCreate()
    {
        base.OnCreate();
        mainHandler = new Handler(Looper.MainLooper ?? throw new InvalidOperationException("Main looper is unavailable."));
        Volatile.Write(ref current, this);
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == StopAction)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        try
        {
            if (intent?.Action != StartAction)
                throw new InvalidOperationException("The noise service received an invalid action.");
            if (started) return StartCommandResult.NotSticky;
            StartForegroundNotification();
            audioManager = (AudioManager?)GetSystemService(AudioService)
                ?? throw new InvalidOperationException("Audio manager is unavailable.");
            var power = (PowerManager?)GetSystemService(PowerService)
                ?? throw new InvalidOperationException("Power manager is unavailable.");
            wakeLock = power.NewWakeLock(WakeLockFlags.Partial, "BedsideAlarmClock:NoisePlayback")
                ?? throw new InvalidOperationException("Noise playback wake lock is unavailable.");
            wakeLock.Acquire();
            noiseType = (int)ClockSettings.ReadNoiseType(Preferences.Default.Get(ClockSettings.NoiseTypeKey, "Brown"));
            track = CreateTrack();
            SetVolumeLocked(0);
            started = true;
            playbackState.Start(AlarmPlaybackService.Current is not null);
            var player = track;
            workerStarted = true;
            _ = Task.Run(() => GenerateAudio(player, cancellation.Token));
            lock (sync)
            {
                if (AlarmPlaybackService.Current is null)
                    RequestFocusLocked();
            }
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StopForError(ex);
        }
        return StartCommandResult.NotSticky;
    }

    public void OnAudioFocusChange(AudioFocus focusChange)
    {
        try
        {
            lock (sync)
            {
                if (closing || !started) return;
                switch (focusChange)
                {
                    case AudioFocus.Gain:
                        playbackState.SetFocus(true);
                        ApplyVolumeLocked();
                        break;
                    case AudioFocus.LossTransient:
                    case AudioFocus.LossTransientCanDuck:
                        playbackState.SetFocus(false);
                        ApplyVolumeLocked();
                        break;
                    case AudioFocus.Loss:
                        playbackState.SetFocus(false);
                        ApplyVolumeLocked();
                        mainHandler?.Post(() => StopForError(new InvalidOperationException("Noise stopped because another app took audio focus.")));
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            StopForError(ex);
        }
    }

    private void ResumeAfterAlarm()
    {
        try
        {
            lock (sync)
            {
                if (closing || !started || AlarmPlaybackService.Current is not null) return;
                if (!focusRequested)
                    RequestFocusLocked();
                else
                    ApplyVolumeLocked();
            }
        }
        catch (Exception ex)
        {
            StopForError(ex);
        }
    }

    private void RequestFocusLocked()
    {
        var manager = audioManager ?? throw new InvalidOperationException("Audio manager is unavailable.");
        AudioFocusRequest result;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            if (focusRequest is null)
            {
                using var attributesBuilder = new AudioAttributes.Builder();
                attributesBuilder.SetUsage(AudioUsageKind.Media);
                attributesBuilder.SetContentType(AudioContentType.Music);
                using var attributes = attributesBuilder.Build()
                    ?? throw new InvalidOperationException("Noise audio attributes are unavailable.");
                using var builder = new AudioFocusRequestClass.Builder(AudioFocus.Gain);
                builder.SetAudioAttributes(attributes);
                builder.SetWillPauseWhenDucked(true);
                builder.SetOnAudioFocusChangeListener(this, mainHandler
                    ?? throw new InvalidOperationException("Noise audio handler is unavailable."));
                focusRequest = builder.Build()
                    ?? throw new InvalidOperationException("Noise audio focus request is unavailable.");
            }
            result = manager.RequestAudioFocus(focusRequest);
        }
        else
            result = manager.RequestAudioFocus(this, global::Android.Media.Stream.Music, AudioFocus.Gain);
        focusRequested = result == AudioFocusRequest.Granted;
        playbackState.SetFocus(focusRequested);
        if (!focusRequested)
            throw new InvalidOperationException("Android did not grant audio focus for noise playback.");
        ApplyVolumeLocked();
    }

    private static AudioTrack CreateTrack()
    {
        const int sampleRate = 44100;
        var minimum = AudioTrack.GetMinBufferSize(sampleRate, ChannelOut.Mono, Encoding.Pcm16bit);
        if (minimum <= 0)
            throw new InvalidOperationException($"Noise audio buffer is unavailable: {minimum}.");
        using var attributesBuilder = new AudioAttributes.Builder();
        attributesBuilder.SetUsage(AudioUsageKind.Media);
        attributesBuilder.SetContentType(AudioContentType.Music);
        using var attributes = attributesBuilder.Build()
            ?? throw new InvalidOperationException("Noise audio attributes are unavailable.");
        using var formatBuilder = new AudioFormat.Builder();
        formatBuilder.SetSampleRate(sampleRate);
        formatBuilder.SetEncoding(Encoding.Pcm16bit);
        formatBuilder.SetChannelMask(ChannelOut.Mono);
        using var format = formatBuilder.Build()
            ?? throw new InvalidOperationException("Noise audio format is unavailable.");
        using var builder = new AudioTrack.Builder();
        builder.SetAudioAttributes(attributes);
        builder.SetAudioFormat(format);
        builder.SetTransferMode(AudioTrackMode.Stream);
        builder.SetBufferSizeInBytes(Math.Max(minimum, 8192));
        var player = builder.Build() ?? throw new InvalidOperationException("Noise audio player is unavailable.");
        if (player.State != AudioTrackState.Initialized)
        {
            player.Dispose();
            throw new InvalidOperationException("Noise audio player could not be initialized.");
        }
        return player;
    }

    private void GenerateAudio(AudioTrack player, CancellationToken token)
    {
        try
        {
            var generator = new NoiseGenerator();
            var buffer = new short[1024];
            token.ThrowIfCancellationRequested();
            player.Play();
            while (!token.IsCancellationRequested)
            {
                generator.Fill(buffer, (NoiseType)Volatile.Read(ref noiseType));
                var offset = 0;
                while (offset < buffer.Length && !token.IsCancellationRequested)
                {
                    var written = player.Write(buffer, offset, buffer.Length - offset);
                    if (written <= 0)
                        throw new InvalidOperationException($"Noise audio write failed: {written}.");
                    offset += written;
                }
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                StopForError(ex);
        }
        finally
        {
            try { player.Release(); }
            catch (Exception ex) { Log.Error(Tag, $"Could not release noise player: {ex}"); }
            player.Dispose();
        }
    }

    private void SetVolumeLocked(float volume)
    {
        var result = (track ?? throw new InvalidOperationException("Noise audio player is unavailable.")).SetVolume(volume);
        if ((int)result != 0)
            throw new InvalidOperationException($"Could not set noise audio volume: {result}.");
    }

    private void ApplyVolumeLocked()
    {
        playbackState.SetAlarmActive(AlarmPlaybackService.Current is not null);
        SetVolumeLocked(playbackState.ShouldPlay ? 1 : 0);
    }

    private void StartForegroundNotification()
    {
        var notifications = (NotificationManager?)GetSystemService(NotificationService)
            ?? throw new InvalidOperationException("Notification manager is unavailable.");
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            using var channel = new NotificationChannel(ChannelId, "Nighttime noise", NotificationImportance.Low);
            notifications.CreateNotificationChannel(channel);
        }
        using var stopIntent = new Intent(this, typeof(NoisePlaybackService)).SetAction(StopAction);
        using var stop = PendingIntent.GetService(this, 0, stopIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)
            ?? throw new InvalidOperationException("Noise stop action is unavailable.");
        using var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(this, ChannelId)
            : new Notification.Builder(this);
        using var notification = builder.SetContentTitle("Nighttime noise")
            .SetContentText("Noise is on")
            .SetSmallIcon(global::Android.Resource.Drawable.IcLockSilentModeOff)
            .SetOngoing(true)
            .AddAction(new Notification.Action.Builder(null, "Stop", stop).Build())
            .Build() ?? throw new InvalidOperationException("Noise notification is unavailable.");
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, ForegroundService.TypeMediaPlayback);
        else
            StartForeground(NotificationId, notification);
    }

    private void StopForError(Exception ex)
    {
        Log.Error(Tag, $"Noise playback stopped: {ex}");
        if (mainHandler?.Post(() =>
        {
            try
            {
                var notifications = (NotificationManager?)GetSystemService(NotificationService);
                using var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
                    ? new Notification.Builder(this, ChannelId)
                    : new Notification.Builder(this);
                using var notification = builder.SetContentTitle("Nighttime noise stopped")
                    .SetContentText(ex.Message)
                    .SetSmallIcon(global::Android.Resource.Drawable.IcDialogAlert)
                    .SetAutoCancel(true)
                    .Build();
                if (notifications is not null && notification is not null)
                    notifications.Notify(NotificationId + 1, notification);
            }
            catch (Exception notificationError)
            {
                Log.Error(Tag, $"Could not report noise playback error: {notificationError}");
            }
            using var toast = Toast.MakeText(this, $"Noise stopped: {ex.Message}", ToastLength.Long);
            toast?.Show();
            StopSelf();
        }) != true)
        {
            Log.Error(Tag, "Could not report the noise error on the main thread.");
            StopSelf();
        }
    }

    public override void OnDestroy()
    {
        lock (sync)
        {
            closing = true;
            playbackState.Stop();
            cancellation.Cancel();
            try { track?.Stop(); }
            catch (Exception ex) { Log.Warn(Tag, $"Could not stop noise player: {ex}"); }
            if (!workerStarted)
            {
                track?.Release();
                track?.Dispose();
            }
            if (audioManager is not null && focusRequested)
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    if (focusRequest is not null)
                        audioManager.AbandonAudioFocusRequest(focusRequest);
                }
                else
                    audioManager.AbandonAudioFocus(this);
            }
            focusRequest?.Dispose();
            if (wakeLock?.IsHeld == true) wakeLock.Release();
            wakeLock?.Dispose();
            Volatile.Write(ref current, null);
        }
        StateChanged?.Invoke();
        base.OnDestroy();
    }
}
