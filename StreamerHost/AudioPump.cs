using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace StreamerHost
{
    /// <summary>
    /// Captures what Windows is playing and/or the default microphone through WASAPI
    /// and feeds FFmpeg one mixed track on its stdin. No virtual audio driver is needed.
    /// Both sources share a clock that is lined up with the first video frame.
    /// </summary>
    public sealed class AudioPump : IDisposable
    {
        // Time allowed for capture bursts to arrive before a moment is mixed.
        private static readonly TimeSpan Latency = TimeSpan.FromMilliseconds(200);

        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource<long> _firstFrame =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<(AudioTimeline Timeline, double Gain)> _sources = new();
        private readonly Action<string> _log;
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public AudioPump(AudioSettings settings, Action<string> log)
        {
            _log = log;
            if (settings.Game) AddSource(DataFlow.Render, "Game audio", settings.GameVolume);
            if (settings.Mic) AddSource(DataFlow.Capture, "Microphone", settings.MicVolume);
        }

        /// <summary>Starts the track at the moment FFmpeg captured its first video frame.</summary>
        public void AlignToVideo(DateTime firstVideoFrameUtc) =>
            _firstFrame.TrySetResult(ToFrame(firstVideoFrameUtc - _startedUtc));

        public void Start(Stream ffmpegInput) => _ = Task.Run(() => PumpAsync(ffmpegInput));

        public void Dispose() => _stop.Cancel();

        /// <summary>Opens the default microphone once, which is what makes Windows ask for permission.</summary>
        public static void TouchMicrophone()
        {
            using var devices = new MMDeviceEnumerator();
            using MMDevice device = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            using var capture = new SharedCapture(device, loopback: false);
            capture.StartRecording();
            Thread.Sleep(100);
            capture.StopRecording();
        }

        private static long ToFrame(TimeSpan time) => (long)(time.TotalSeconds * AudioTimeline.SampleRate);

        private void AddSource(DataFlow flow, string label, double gain)
        {
            var timeline = new AudioTimeline();
            _sources.Add((timeline, gain));
            _ = Task.Run(() => CaptureAsync(flow, label, timeline));
        }

        // Follows the Windows default device, so plugging in a headset mid-stream keeps the sound.
        private async Task CaptureAsync(DataFlow flow, string label, AudioTimeline timeline)
        {
            string lastMessage = null;
            void LogOnce(string message)
            {
                if (message != lastMessage) _log(message);
                lastMessage = message;
            }

            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var devices = new MMDeviceEnumerator();
                    using MMDevice device = devices.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                    using var capture = new SharedCapture(device, loopback: flow == DataFlow.Render);
                    var stopped = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
                    capture.DataAvailable += (_, e) => timeline.Write(
                        MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded)), ToFrame(_clock.Elapsed));
                    capture.RecordingStopped += (_, e) => stopped.TrySetResult(e.Exception);
                    capture.StartRecording();
                    LogOnce($"{label}: capturing {device.FriendlyName}");

                    while (await Task.WhenAny(stopped.Task, Task.Delay(1000, _stop.Token)) != stopped.Task &&
                           !_stop.IsCancellationRequested)
                    {
                        using MMDevice current = devices.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                        if (current.ID != device.ID) break;
                    }
                }
                catch (Exception ex) when (!_stop.IsCancellationRequested)
                {
                    LogOnce($"{label} is unavailable, sending silence until it returns: {ex.Message}");
                }
                catch (Exception)
                {
                    return; // Stopping.
                }

                try { await Task.Delay(500, _stop.Token); } catch (OperationCanceledException) { }
            }
        }

        private async Task PumpAsync(Stream output)
        {
            try
            {
                long position;
                try
                {
                    position = await _firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(5), _stop.Token);
                }
                catch (TimeoutException)
                {
                    _log("FFmpeg did not report its first video frame; audio sync is approximate.");
                    position = ToFrame(_clock.Elapsed);
                }

                while (!_stop.IsCancellationRequested)
                {
                    // At most one second per write, so catching up stays cheap.
                    int frames = (int)Math.Clamp(ToFrame(_clock.Elapsed - Latency) - position, 0, AudioTimeline.SampleRate);
                    if (frames > 0)
                    {
                        var mix = new float[frames * AudioTimeline.Channels];
                        foreach ((AudioTimeline timeline, double gain) in _sources)
                        {
                            timeline.MixInto(mix, position, gain);
                        }
                        var pcm = new short[mix.Length];
                        AudioTimeline.ToPcm(mix, pcm);
                        await output.WriteAsync(MemoryMarshal.AsBytes<short>(pcm).ToArray(), _stop.Token);
                        await output.FlushAsync(_stop.Token);
                        position += frames;
                    }
                    if (frames < AudioTimeline.SampleRate) await Task.Delay(20, _stop.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // The stream ended.
            }
            catch (Exception ex)
            {
                _log("Audio stopped unexpectedly: " + ex.Message);
            }
            finally
            {
                _stop.Cancel();
            }
        }

        // Windows converts any device format to 48 kHz stereo.
        private sealed class SharedCapture : WasapiCapture
        {
            private readonly bool _loopback;

            // Event-driven, so each burst is timed to about 10 ms instead of 50.
            public SharedCapture(MMDevice device, bool loopback)
                : base(device, useEventSync: true, audioBufferMillisecondsLength: 100)
            {
                _loopback = loopback;
                WaveFormat = new WaveFormat(AudioTimeline.SampleRate, 16, AudioTimeline.Channels);
            }

            protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
                AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality |
                (_loopback ? AudioClientStreamFlags.Loopback : AudioClientStreamFlags.None);
        }
    }

    /// <summary>Which sources to mix, with linear gains (1.0 = unity).</summary>
    public sealed record AudioSettings(bool Game, double GameVolume, bool Mic, double MicVolume)
    {
        public bool Any => Game || Mic;
    }
}
