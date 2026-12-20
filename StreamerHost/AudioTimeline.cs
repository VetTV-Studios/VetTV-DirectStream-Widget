using System.Runtime.InteropServices;

namespace StreamerHost
{
    /// <summary>
    /// Buffers one 48 kHz stereo source by absolute frame number, so sources that
    /// stop and start (Windows sends no loopback data while nothing plays) stay in
    /// step with the clock. Anything missing reads as silence.
    /// </summary>
    public sealed class AudioTimeline
    {
        public const int SampleRate = 48000;
        public const int Channels = 2;

        // Capture arrives in bursts, so only a larger gap means real silence or clock drift.
        private const int ToleranceFrames = SampleRate / 10;

        private readonly object _lock = new();
        private readonly List<short> _samples = new();
        private long _start;

        private long End => _start + _samples.Count / Channels;

        /// <summary>Adds interleaved samples whose last frame was captured at endFrame.</summary>
        public void Write(ReadOnlySpan<short> pcm, long endFrame)
        {
            lock (_lock)
            {
                long begin = endFrame - pcm.Length / Channels;
                if (begin > End + ToleranceFrames)
                {
                    if (_samples.Count == 0)
                    {
                        _start = begin;
                    }
                    else
                    {
                        int gap = checked((int)(begin - End) * Channels);
                        CollectionsMarshal.SetCount(_samples, _samples.Count + gap);
                        CollectionsMarshal.AsSpan(_samples)[^gap..].Clear();
                    }
                }
                else if (begin < End - ToleranceFrames)
                {
                    long overlap = Math.Min((End - begin) * Channels, pcm.Length);
                    pcm = pcm[(int)overlap..];
                }
                _samples.AddRange(pcm);
            }
        }

        /// <summary>Adds the frames from fromFrame onwards into mix and forgets everything up to its end.</summary>
        public void MixInto(Span<float> mix, long fromFrame, double gain)
        {
            lock (_lock)
            {
                long toFrame = fromFrame + mix.Length / Channels;
                long first = Math.Max(fromFrame, _start);
                long last = Math.Min(toFrame, End);
                if (last > first)
                {
                    ReadOnlySpan<short> source = CollectionsMarshal.AsSpan(_samples)
                        .Slice((int)(first - _start) * Channels, (int)(last - first) * Channels);
                    Span<float> target = mix[((int)(first - fromFrame) * Channels)..];
                    for (int i = 0; i < source.Length; i++)
                    {
                        target[i] += (float)(source[i] * gain);
                    }
                }

                if (End <= toFrame)
                {
                    _samples.Clear();
                    _start = toFrame;
                }
                else if (toFrame > _start)
                {
                    _samples.RemoveRange(0, (int)(toFrame - _start) * Channels);
                    _start = toFrame;
                }
            }
        }

        /// <summary>Converts a mix to PCM, limiting peaks instead of letting them wrap around.</summary>
        public static void ToPcm(ReadOnlySpan<float> mix, Span<short> pcm)
        {
            for (int i = 0; i < mix.Length; i++)
            {
                pcm[i] = (short)Math.Clamp(mix[i], short.MinValue, short.MaxValue);
            }
        }
    }
}
