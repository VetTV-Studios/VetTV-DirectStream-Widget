using System;
using System.Collections.Generic;
using DirectStreamWidget;
using StreamerHost;
using Xunit;

namespace StreamerHost.Tests
{
    public class DirectStreamTests
    {
        [Fact]
        public void AudioInputs_ListsOnlyNamedDevices()
        {
            // Build servers may have no audio inputs; an empty list is fine, an exception is not.
            Assert.All(AudioInputs.List(), name => Assert.False(string.IsNullOrWhiteSpace(name)));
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
            List<string> args = FfmpegArgs.Build(q, "h264_amf", Array.Empty<string>(), "rtmp://ingest.vettv.com/live/secret");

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
            List<string> args = FfmpegArgs.Build(q, "h264_nvenc", Array.Empty<string>(), "rtmp://ingest.vettv.com/live/k");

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
        public void Build_MixesTwoAudioSourcesWithPerSourceVolumeAndNormalizeZero()
        {
            QualityPreset q = QualityPresets.Resolve("1080p30 - 4500k");
            List<string> args = FfmpegArgs.Build(
                q,
                "libx264",
                new[] { FfmpegArgs.DesktopAudioDevice, "USB Mic" },
                new[] { 0.75, 1.0 },
                "rtmps://live-api-s.facebook.com:443/rtmp/k");

            int fcIdx = args.IndexOf("-filter_complex");
            Assert.True(fcIdx >= 0);
            Assert.Contains("[1:a:0]volume=0.75[a1];[2:a:0]volume=1[a2];[a1][a2]amix=inputs=2:duration=longest:normalize=0[aout]", args[fcIdx + 1]);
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
