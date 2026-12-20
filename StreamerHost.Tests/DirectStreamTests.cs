using System;
using System.Collections.Generic;
using System.Linq;
using DirectStreamWidget;
using StreamerHost;
using Xunit;

namespace StreamerHost.Tests
{
    public class DirectStreamTests
    {
        private static short[] Tone(int frames, short value) =>
            Enumerable.Repeat(value, frames * AudioTimeline.Channels).ToArray();

        private static float[] Mix(AudioTimeline timeline, long from, int frames, double gain = 1.0)
        {
            var mix = new float[frames * AudioTimeline.Channels];
            timeline.MixInto(mix, from, gain);
            return mix;
        }

        [Fact]
        public void AudioTimeline_PlaysBackAtTheRightTimeAndFillsGapsWithSilence()
        {
            var timeline = new AudioTimeline();
            timeline.Write(Tone(480, 1000), endFrame: 10480);
            timeline.Write(Tone(480, 2000), endFrame: 30480); // Nothing played in between.

            float[] mix = Mix(timeline, from: 9000, frames: 22000);
            float At(long frame) => mix[(frame - 9000) * AudioTimeline.Channels];
            Assert.Equal(0, At(9999));
            Assert.Equal(1000, At(10000));
            Assert.Equal(1000, At(10479));
            Assert.Equal(0, At(10480));
            Assert.Equal(0, At(29999));
            Assert.Equal(2000, At(30000));
            Assert.Equal(0, At(30480));
        }

        [Fact]
        public void AudioTimeline_JitterDoesNotBreakUpContinuousSound()
        {
            var timeline = new AudioTimeline();
            timeline.Write(Tone(4800, 500), endFrame: 104800);
            timeline.Write(Tone(4800, 500), endFrame: 109600 + 2400); // Delivered 50 ms late.
            timeline.Write(Tone(4800, 500), endFrame: 114400 - 1000); // Delivered early.

            Assert.All(Mix(timeline, from: 100000, frames: 14400), sample => Assert.Equal(500, sample));
        }

        [Fact]
        public void AudioTimeline_DropsSoundThatWasAlreadySent()
        {
            var timeline = new AudioTimeline();
            Mix(timeline, from: 0, frames: 48000);
            timeline.Write(Tone(9600, 700), endFrame: 48000 + 100); // Almost entirely in the past.

            Assert.Equal(0, Mix(timeline, from: 48000, frames: 4800)[^1]);
        }

        [Fact]
        public void AudioTimeline_AppliesGainAndLimitsPeaks()
        {
            var game = new AudioTimeline();
            var mic = new AudioTimeline();
            game.Write(Tone(100, 20000), endFrame: 10100);
            mic.Write(Tone(100, 30000), endFrame: 10100);
            var mix = new float[200];
            game.MixInto(mix, 10000, 0.5);
            Assert.Equal(10000, mix[0]);
            mic.MixInto(mix, 10000, 1.0);

            var pcm = new short[200];
            AudioTimeline.ToPcm(mix, pcm);
            Assert.All(pcm, sample => Assert.Equal(short.MaxValue, sample));
        }

        [Fact]
        public void TryParseCaptureStart_ReadsOnlyWallClockTimes()
        {
            Assert.True(StreamHelpers.TryParseCaptureStart(
                "  Duration: N/A, start: 1766179638.500000, bitrate: 3981337 kb/s", out DateTime start));
            Assert.Equal(new DateTime(2025, 12, 19, 21, 27, 18, 500, DateTimeKind.Utc), start, TimeSpan.FromMilliseconds(1));
            Assert.False(StreamHelpers.TryParseCaptureStart("  Duration: N/A, start: 0.000000, bitrate: 1536 kb/s", out _));
            Assert.False(StreamHelpers.TryParseCaptureStart("  Duration: N/A, bitrate: 1536 kb/s", out _));
        }

        [Fact]
        public void ResolveEncoder_Auto_PicksFirstAvailableInPriorityOrder()
        {
            Assert.Equal("h264_nvenc", FfmpegArgs.ResolveEncoder("Auto (NVENC/QSV/AMF/x264)", new[] { "h264_nvenc", "libx264" }));
            Assert.Equal("h264_qsv", FfmpegArgs.ResolveEncoder("Auto", new[] { "h264_qsv", "h264_amf", "libx264" }));
            Assert.Equal("h264_amf", FfmpegArgs.ResolveEncoder("Auto", new[] { "h264_amf", "libx264" }));
            Assert.Equal("libx264", FfmpegArgs.ResolveEncoder("Auto", new[] { "libx264" }));
            Assert.Equal("libx264", FfmpegArgs.ResolveEncoder("Auto", Array.Empty<string>()));
        }

        [Fact]
        public void ResolveEncoder_ExplicitAndUnknown()
        {
            Assert.Equal("h264_nvenc", FfmpegArgs.ResolveEncoder("NVIDIA NVENC", null));
            Assert.Equal("h264_qsv", FfmpegArgs.ResolveEncoder("Intel QSV", null));
            Assert.Equal("h264_amf", FfmpegArgs.ResolveEncoder("AMD AMF", null));
            Assert.Equal("libx264", FfmpegArgs.ResolveEncoder("x264 (CPU)", null));
            Assert.Equal("libx264", FfmpegArgs.ResolveEncoder("UnknownEncoder", null));
        }

        [Fact]
        public void Build_AmfUsesQualityAndUsageInsteadOfPreset()
        {
            QualityPreset q = QualityPresets.Resolve("1080p60 - 6000k");
            List<string> args = FfmpegArgs.Build(q, "h264_amf", audio: false, "rtmp://ingest.vettv.com/live/secret");

            Assert.DoesNotContain("-preset", args);
            int qualityIdx = args.IndexOf("-quality");
            Assert.True(qualityIdx >= 0 && args[qualityIdx + 1] == "balanced");
            int usageIdx = args.IndexOf("-usage");
            Assert.True(usageIdx >= 0 && args[usageIdx + 1] == "ultralowlatency");
            Assert.Contains("-flvflags", args);
            Assert.Contains("no_duration_filesize", args);
        }

        [Fact]
        public void Build_PreservesAspectRatioWithLetterboxPadAndTwoSecondGop()
        {
            QualityPreset q = QualityPresets.Resolve("1440p60 - 9000k");
            List<string> args = FfmpegArgs.Build(q, "h264_nvenc", audio: false, "rtmp://ingest.vettv.com/live/k");

            int vfIdx = args.IndexOf("-vf");
            Assert.True(vfIdx >= 0);
            Assert.Contains("scale=2560:1440:force_original_aspect_ratio=decrease", args[vfIdx + 1]);
            Assert.Contains("pad=2560:1440:(ow-iw)/2:(oh-ih)/2:black", args[vfIdx + 1]);

            int gIdx = args.IndexOf("-g");
            Assert.Equal("120", args[gIdx + 1]);

            int bufIdx = args.IndexOf("-bufsize");
            Assert.Equal("18000k", args[bufIdx + 1]);
        }

        [Fact]
        public void Build_ReadsMixedAudioFromStdinOnlyWhenEnabled()
        {
            QualityPreset q = QualityPresets.Resolve("1080p30 - 4500k");
            string with = string.Join(' ', FfmpegArgs.Build(q, "libx264", audio: true, "rtmp://example.com/live/k"));
            Assert.Contains("-i desktop -probesize 32 -analyzeduration 0 -f s16le -ar 48000 -ac 2 -i pipe:0 ", with);
            Assert.Contains("-map 0:v:0 -map 1:a:0 -c:a aac", with);
            Assert.DoesNotContain("dshow", with);

            List<string> without = FfmpegArgs.Build(q, "libx264", audio: false, "rtmp://example.com/live/k");
            Assert.Contains("-an", without);
            Assert.DoesNotContain("pipe:0", without);
        }

        [Fact]
        public void BuildTargetUrl_ValidatesSchemeAndHandlesPlaceholders()
        {
            Assert.Equal("rtmp://live.twitch.tv/app/live_abc123", StreamHelpers.BuildTargetUrl("rtmp://live.twitch.tv/app/", "live_abc123"));
            Assert.Equal("rtmps://example.com/live/mykey/end", StreamHelpers.BuildTargetUrl("rtmps://example.com/live/{stream_key}/end", "mykey"));
            Assert.Equal("rtmp://example.com/live?k=mykey", StreamHelpers.BuildTargetUrl("rtmp://example.com/live?k={key}", "mykey"));

            Assert.Throws<ArgumentException>(() => StreamHelpers.BuildTargetUrl("https://example.com/live", "key"));
            Assert.Throws<ArgumentException>(() => StreamHelpers.BuildTargetUrl("", "key"));
        }

        [Fact]
        public void RedactSecrets_ScrubsTargetBaseUrlAndKey()
        {
            string url = "rtmp://live.twitch.tv/app";
            string key = "live_99999_superSecretKey+1";
            string target = StreamHelpers.BuildTargetUrl(url, key);

            string line = $"Opening '{target}' failed for key {key} and url {url}";
            string redacted = StreamHelpers.RedactSecrets(line, target, url, key);

            Assert.DoesNotContain("superSecretKey", redacted);
            Assert.DoesNotContain("live.twitch.tv", redacted);
            Assert.Contains("[redacted RTMP target]", redacted);
            Assert.Contains("[redacted]", redacted);
        }

        [Fact]
        public void ReconnectBackoff_MatchesSchedule()
        {
            Assert.Equal(5, StreamHelpers.MaxReconnectAttempts);
            Assert.Equal(2, StreamHelpers.GetReconnectDelaySeconds(0));
            Assert.Equal(5, StreamHelpers.GetReconnectDelaySeconds(1));
            Assert.Equal(10, StreamHelpers.GetReconnectDelaySeconds(2));
            Assert.Equal(20, StreamHelpers.GetReconnectDelaySeconds(3));
            Assert.Equal(30, StreamHelpers.GetReconnectDelaySeconds(4));
            Assert.Equal(30, StreamHelpers.GetReconnectDelaySeconds(99));
        }

        [Fact]
        public void ChatOverlayUriBuilder_ParsesChannelsUrlsAndHyphenatedKickSlugs()
        {
            Assert.Equal(
                "https://www.twitch.tv/popout/vettv/chat?popout=",
                ChatOverlayUriBuilder.Build("Twitch", "https://www.twitch.tv/vettv").AbsoluteUri);

            Assert.Equal(
                "https://www.twitch.tv/popout/vettv_live/chat?popout=",
                ChatOverlayUriBuilder.Build("Twitch", "@vettv_live").AbsoluteUri);

            Assert.Equal(
                "https://kick.com/vet-tv-gaming/chatroom",
                ChatOverlayUriBuilder.Build("Kick (paste your Kick ingest URL)", "https://kick.com/vet-tv-gaming").AbsoluteUri);

            Assert.Equal(
                "https://www.youtube.com/live_chat?is_popout=1&v=dQw4w9WgXcQ",
                ChatOverlayUriBuilder.Build("YouTube", "https://www.youtube.com/watch?v=dQw4w9WgXcQ").AbsoluteUri);

            Assert.Equal(
                "https://vettvstudios.com/live",
                ChatOverlayUriBuilder.Build("VetTV", "https://vettvstudios.com/live").AbsoluteUri);

            Assert.Throws<ArgumentException>(() => ChatOverlayUriBuilder.Build("Facebook", "http://facebook.com/live"));
        }
    }
}
