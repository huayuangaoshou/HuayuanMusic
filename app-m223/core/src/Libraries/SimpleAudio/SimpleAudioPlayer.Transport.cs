using ManagedBass;
using ManagedBass.Fx;

namespace SimpleAudio;

public partial class SimpleAudioPlayer : IDisposable
{
    private const int RemoteStreamLoadAttempts = 3;
    private const int RemoteStreamRetryDelayMilliseconds = 300;

    private long streamGeneration;

    public string? LastErrorDetail { get; private set; }

    public bool Load(string url)
    {
        return LoadCore(sourceFlags => CreateSourceStream(url, sourceFlags));
    }

    public bool Load(Stream inputStream, long contentLength, string sourceDescription, IDisposable? owner = null)
    {
        ArgumentNullException.ThrowIfNull(inputStream);

        var managedSource = new ManagedStreamSource(inputStream, contentLength, owner);
        bool loaded = false;
        try
        {
            // Completed local buffers can seek immediately, including before the first Play.
            // Streaming provider sources keep the existing buffered read path.
            var system = inputStream is MemoryStream or FileStream && inputStream.CanSeek
                ? StreamSystem.NoBuffer : StreamSystem.Buffer;
            loaded = LoadCore(sourceFlags =>
                Bass.CreateStream(system, sourceFlags, managedSource.CreateProcedures(), IntPtr.Zero),
                managedSource);
            return loaded;
        }
        finally
        {
            if (!loaded) managedSource.Dispose();
        }
    }

    private readonly Lock loadGate = new();

    private bool LoadCore(Func<BassFlags, int> createSourceStream, IDisposable? streamSourceOwner = null)
    {
        lock (loadGate)
        {
            Stop();
            LastErrorDetail = null;
            try
            {
                lock (BassDeviceGate)
                    return OpenChannel(createSourceStream, streamSourceOwner);
            }
            catch
            {
                Stop();
                throw;
            }
        }
    }

    private bool OpenChannel(Func<BassFlags, int> createSourceStream, IDisposable? streamSourceOwner)
    {
        var flags = BassFlags.Default | BassFlags.Float;
        var sourceFlags = flags | BassFlags.Decode;
        var sourceStream = 0;
        if (!TryInitializeOutputDevice(_preferredOutputDeviceId, out _))
        {
            _preferredOutputDeviceId = Bass.DefaultDevice;
            if (!TryInitializeOutputDevice(Bass.DefaultDevice, out _))
            {
                LastErrorDetail = $"音频输出设备初始化失败，preferredDevice={_preferredOutputDeviceId}";
                return false;
            }
        }

        sourceStream = createSourceStream(sourceFlags);

        if (sourceStream != 0)
        {
            try { Stream = BassFx.TempoCreate(sourceStream, flags | BassFlags.FxFreeSource); }
            catch
            {
                Bass.StreamFree(sourceStream);
                throw;
            }
            if (Stream == 0)
                Bass.StreamFree(sourceStream);
            else
            {
                SourceStream = sourceStream;
                StreamSourceOwner = streamSourceOwner;
            }
        }

        if (Stream == 0)
        {
            LastErrorDetail = $"BASS CreateStream 失败: error={Bass.LastError}";
            Console.WriteLine(LastErrorDetail);
            return false;
        }

        // BASS can reuse a channel handle. Reject callbacks from any retired load.
        long generation = Volatile.Read(ref streamGeneration);
        SyncProcedure endSync = (_, channel, _, _) =>
        {
            if (channel != 0 && channel == Stream && generation == Volatile.Read(ref streamGeneration))
                PlaybackEnded?.Invoke();
        };
        EndSyncProc = endSync;
        if (Bass.ChannelSetSync(Stream, SyncFlags.End, 0, endSync, IntPtr.Zero) == 0)
        {
            LastErrorDetail = $"BASS 结束事件注册失败: error={Bass.LastError}";
            Stop();
            return false;
        }

        PeakEqHandle = 0;
        StereoDspHandle = 0;
        ReverbHandle = 0;
        ChorusHandle = 0;
        EchoHandle = 0;
        HighShelfHandle = 0;
        LowPassHandle = 0;
        LimiterDspHandle = 0;
        TransitionGain = 1.0f;
        TransitionToneDepth = 0f;

        ApplyEQ();
        ApplySpatialEffects();
        ApplyTransitionTone();
        ApplyPlaybackSpeed();
        UpdateActualVolume();

        return true;
    }

    private static int CreateSourceStream(string source, BassFlags sourceFlags)
    {
        if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            for (var attempt = 1; attempt <= RemoteStreamLoadAttempts; attempt++)
            {
                var stream = Bass.CreateStream(source, 0, sourceFlags, null, IntPtr.Zero);
                if (stream != 0)
                    return stream;

                if (attempt < RemoteStreamLoadAttempts)
                    Thread.Sleep(RemoteStreamRetryDelayMilliseconds * attempt);
            }

            return 0;
        }

        return File.Exists(source)
            ? Bass.CreateStream(source, 0, 0, sourceFlags)
            : 0;
    }

    public void Play()
    {
        lock (BassDeviceGate)
        {
            if (Stream == 0 || _cutoff != null) return;
            var fade = DesktopMicroFade && !IsPlaying;
            if (fade) Bass.ChannelSetAttribute(Stream,ChannelAttribute.Volume,0);
            if (!Bass.ChannelPlay(Stream))
            {
                LastErrorDetail = $"BASS ChannelPlay 失败: error={Bass.LastError}";
                Console.WriteLine($"[Play Error] {Bass.LastError}");
            }
            else if (fade) Bass.ChannelSlideAttribute(Stream,ChannelAttribute.Volume,EffectiveVolume(),65);
        }
    }

    public void Pause()
    {
        lock (BassDeviceGate)
        {
            if (Stream != 0 && IsPlaying) Bass.ChannelPause(Stream);
        }
    }

    public static bool DesktopMicroFade { get; set; }

    internal async Task FadeOutAsync()
    {
        int stream;
        lock(BassDeviceGate)
        {
            stream=Stream;
            if(!DesktopMicroFade || stream==0 || !IsPlaying ||
               !Bass.ChannelSlideAttribute(stream,ChannelAttribute.Volume,0,65))return;
        }
        await Task.Delay(65);
    }

    public void Stop()
    {
        IDisposable? streamSourceOwner;
        lock (BassDeviceGate)
        {
            _cutoffTimer?.Dispose();
            _cutoffTimer = null;
            _cutoff?.Terminal.TrySetCanceled();
            _cutoff = null;
            Interlocked.Increment(ref streamGeneration);
            var stream = Stream;
            var sourceStream = SourceStream;
            Stream = 0;
            SourceStream = 0;
            streamSourceOwner = StreamSourceOwner;
            StreamSourceOwner = null;

            if (stream != 0)
            {
                Bass.ChannelStop(stream);
                if (!Bass.StreamFree(stream) && sourceStream != 0)
                    Bass.StreamFree(sourceStream);
            }
        }

        TransitionGain = 1.0f;
        TransitionToneDepth = 0f;
        streamSourceOwner?.Dispose();
    }

    public static void Free()
    {
        lock (BassDeviceGate)
        {
            for (var deviceId = 1; Bass.GetDeviceInfo(deviceId, out var info); deviceId++)
            {
                if (!info.IsInitialized)
                {
                    continue;
                }

                try
                {
                    Bass.CurrentDevice = deviceId;
                    Bass.Free();
                }
                catch
                {
                    // Best-effort shutdown; process exit will release any remaining native handles.
                }
            }
        }
    }

    public bool SetOutputDevice(int deviceId) => SwitchOutput(deviceId, this, null);

    internal static bool SwitchOutput(int deviceId, SimpleAudioPlayer first, SimpleAudioPlayer? second)
    {
        lock (BassDeviceGate)
        {
            int previous = Bass.CurrentDevice;
            if (!TryInitializeOutputDevice(deviceId, out var target))
            {
                first.LastErrorDetail = $"音频输出设备切换失败，device={deviceId}";
                return false;
            }

            int original = first.Stream == 0 ? 0 : Bass.ChannelGetDevice(first.Stream);
            bool moved = first.Stream != 0 && original != target;
            if (first.MoveChannel(target))
            {
                if (second == null || second.MoveChannel(target))
                {
                    _preferredOutputDeviceId = deviceId;
                    return true;
                }
                first.LastErrorDetail = second.LastErrorDetail;
                if (moved && !first.MoveChannel(original))
                    first.LastErrorDetail = "音频输出设备切换和回退均失败";
            }
            if (previous > 0) Bass.CurrentDevice = previous;
            return false;
        }
    }

    private bool MoveChannel(int device)
    {
        if (Stream == 0 || Bass.ChannelGetDevice(Stream) == device) return true;
        if (!Bass.ChannelSetDevice(Stream, device))
        {
            LastErrorDetail = $"BASS ChannelSetDevice 失败: device={device}, error={Bass.LastError}";
            return false;
        }
        UpdateActualVolume();
        return true;
    }

    public void SetVolume(float volume)
    {
        if (Stream != 0)
        {
            UserVolume = volume;
        }

        UpdateActualVolume();
    }

    public float GetVolume()
    {
        if (Stream != 0 && Bass.ChannelGetAttribute(Stream, ChannelAttribute.Volume, out var vol))
        {
            return vol;
        }

        return 0f;
    }

    public void SetNormalizationGain(float gain)
    {
        VolumeNormalizationGain = Math.Clamp(
            gain,
            TrackVolumeNormalizer.MinNormalizationGain,
            TrackVolumeNormalizer.MaxNormalizationGain);
        UpdateActualVolume();
    }

    public void SetPlaybackSpeed(float speed)
    {
        PlaybackSpeed = Math.Clamp(speed, 0.5f, 2.0f);
        ApplyPlaybackSpeed();
    }

    public float GetPlaybackSpeed()
    {
        return PlaybackSpeed;
    }

    public void SetPosition(TimeSpan time)
    {
        if (Stream == 0)
        {
            return;
        }

        var positionBytes = Bass.ChannelSeconds2Bytes(Stream, time.TotalSeconds);
        Bass.ChannelSetPosition(Stream, positionBytes);
    }

    public void SetPosition(double percentage)
    {
        if (Stream == 0)
        {
            return;
        }

        var len = Bass.ChannelGetLength(Stream);
        if (len > 0)
        {
            var pos = (long)(len * Math.Clamp(percentage, 0.0, 1.0));
            Bass.ChannelSetPosition(Stream, pos);
        }
    }

    public TimeSpan GetDuration()
    {
        if (Stream == 0)
        {
            return TimeSpan.Zero;
        }

        var len = Bass.ChannelGetLength(Stream);
        return len < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Bass.ChannelBytes2Seconds(Stream, len));
    }

    public TimeSpan GetPosition()
    {
        if (Stream == 0)
        {
            return TimeSpan.Zero;
        }

        var pos = Bass.ChannelGetPosition(Stream);
        return pos < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Bass.ChannelBytes2Seconds(Stream, pos));
    }

    public void Dispose()
    {
        Stop();
    }

    private void UpdateActualVolume()
    {
        if (Stream != 0) Bass.ChannelSetAttribute(Stream, ChannelAttribute.Volume, EffectiveVolume());
    }

    private float EffectiveVolume()
    {
            var hasSpatialFx = StereoWidth > 0.001f || ReverbAmount > 0.001f || ChorusMix > 0.001f || EchoMix > 0.001f;
            var toneHeadroom = TransitionToneDepth > 0.001f ? 0.9f : 1.0f;
            var headroom = hasSpatialFx || CurrentEq.Any(g => g > 3f) ? 0.8f : 1.0f;
            var actualVolume = (float)Math.Pow(UserVolume, 2) * VolumeNormalizationGain * headroom * toneHeadroom *
                               Math.Clamp(TransitionGain, 0f, 1.25f);
            // The composite gain can exceed 1.0 (normalization x transition x user volume). Digital
            // amplification past full scale clips at the DAC, and the volume attribute applies after
            // the output limiter, so clamp it to 1.0 to keep the limiter effective.
            return Math.Clamp(actualVolume, 0f, 1f);
    }

    private void ApplyPlaybackSpeed()
    {
        if (Stream == 0)
        {
            return;
        }

        var tempoPercent = (PlaybackSpeed - 1.0f) * 100.0f;
        Bass.ChannelSetAttribute(Stream, ChannelAttribute.Tempo, tempoPercent);
    }

    private static string GetBassPluginName(string baseName)
    {
        if (OperatingSystem.IsWindows())
        {
            return $"{baseName}.dll";
        }

        if (OperatingSystem.IsMacOS())
        {
            return $"lib{baseName}.dylib";
        }

        return $"lib{baseName}.so";
    }
}
