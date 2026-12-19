using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace StreamerHost
{
    /// <summary>One quality choice from the widget's QualityBox.</summary>
    public sealed class QualityPreset
    {
        public string Label { get; }
        public int Width { get; }
        public int Height { get; }
        public int Fps { get; }
        public string VideoBitrate { get; }

        public QualityPreset(string label, int width, int height, int fps, string videoBitrate)
        {
            Label = label;
            Width = width;
            Height = height;
            Fps = fps;
            VideoBitrate = videoBitrate;
        }
    }

    public static class QualityPresets
    {
        // Keys must match the ComboBox item text in Widget1.xaml.
        public static readonly IReadOnlyDictionary<string, QualityPreset> ByLabel =
            new Dictionary<string, QualityPreset>(StringComparer.OrdinalIgnoreCase)
            {
                ["720p60 - 4500k"]  = new QualityPreset("720p60 - 4500k",  1280, 720,  60, "4500k"),
                ["720p30 - 3000k"]  = new QualityPreset("720p30 - 3000k",  1280, 720,  30, "3000k"),
                ["1080p60 - 6000k"] = new QualityPreset("1080p60 - 6000k", 1920, 1080, 60, "6000k"),
                ["1080p30 - 4500k"] = new QualityPreset("1080p30 - 4500k", 1920, 1080, 30, "4500k"),
                ["1440p60 - 9000k"] = new QualityPreset("1440p60 - 9000k", 2560, 1440, 60, "9000k"),
                ["1440p30 - 7000k"] = new QualityPreset("1440p30 - 7000k", 2560, 1440, 30, "7000k"),
                // Legacy label shipped in earlier drafts.
                ["Source - 8000k"]  = new QualityPreset("Source - 8000k", 1920, 1080, 60, "8000k"),
            };

        public static QualityPreset Resolve(string label)
        {
            if (!string.IsNullOrWhiteSpace(label) && ByLabel.TryGetValue(label.Trim(), out QualityPreset preset))
            {
                return preset;
            }
            return ByLabel["1080p60 - 6000k"];
        }
    }

    /// <summary>
    /// Single FFmpeg argument builder for the entire product.
    ///
    /// Highlights:
    ///  - Aspect-ratio-safe scaling + letterboxing so 16:10 / ultrawide monitors
    ///    stream cleanly at 720p/1080p/1440p without stretching.
    ///  - Per-encoder quality/preset flags (NVENC -preset p4 -tune ll,
    ///    QSV -preset medium, AMF -quality balanced -usage ultralowlatency,
    ///    x264 -preset veryfast -tune zerolatency).
    ///  - One mixed PCM audio track on stdin, captured by AudioPump.
    ///  - Real hardware encoder candidate ordering for Auto detection.
    /// </summary>
    public static class FfmpegArgs
    {
        public static readonly string[] AutoEncoderPriority =
        {
            "h264_nvenc",
            "h264_qsv",
            "h264_amf",
            "libx264"
        };

        public static bool IsAutoEncoder(string requested)
        {
            string wanted = (requested ?? "Auto").Trim();
            return string.IsNullOrEmpty(wanted) ||
                   wanted.StartsWith("Auto", StringComparison.OrdinalIgnoreCase);
        }

        public static string ResolveEncoder(string requested, IReadOnlyCollection<string> availableEncoders)
        {
            string wanted = (requested ?? "Auto").Trim();

            if (IsAutoEncoder(wanted))
            {
                foreach (string candidate in AutoEncoderPriority)
                {
                    if (availableEncoders == null || availableEncoders.Contains(candidate))
                    {
                        return candidate;
                    }
                }
                return "libx264";
            }
            if (wanted.IndexOf("QSV", StringComparison.OrdinalIgnoreCase) >= 0) return "h264_qsv";
            if (wanted.IndexOf("NVENC", StringComparison.OrdinalIgnoreCase) >= 0) return "h264_nvenc";
            if (wanted.IndexOf("AMF", StringComparison.OrdinalIgnoreCase) >= 0) return "h264_amf";
            if (wanted.IndexOf("x264", StringComparison.OrdinalIgnoreCase) >= 0) return "libx264";
            return "libx264";
        }

        private static void AddEncoderOptions(List<string> args, string encoder)
        {
            switch (encoder)
            {
                case "h264_nvenc":
                    args.Add("-preset"); args.Add("p4");
                    args.Add("-tune"); args.Add("ll");
                    args.Add("-rc"); args.Add("cbr");
                    break;
                case "h264_qsv":
                    args.Add("-preset"); args.Add("medium");
                    break;
                case "h264_amf":
                    // FFmpeg's h264_amf uses -quality / -usage rather than -preset.
                    args.Add("-quality"); args.Add("balanced");
                    args.Add("-usage"); args.Add("ultralowlatency");
                    break;
                default:
                    // libx264 software encoder
                    args.Add("-preset"); args.Add("veryfast");
                    args.Add("-tune"); args.Add("zerolatency");
                    break;
            }
        }

        /// <summary>
        /// Builds the full FFmpeg argument list. With audio, FFmpeg reads the mixed
        /// 48 kHz stereo track that AudioPump writes to its stdin.
        /// </summary>
        public static List<string> Build(QualityPreset quality, string encoder, bool audio, string target)
        {
            var args = new List<string>
            {
                "-hide_banner",
                "-loglevel", "verbose",
                // Video input: Windows desktop capture. It must stay input 0, because
                // AudioPump lines the audio up with the start time FFmpeg prints for it.
                "-f", "gdigrab",
                "-framerate", quality.Fps.ToString(CultureInfo.InvariantCulture),
                "-i", "desktop",
            };
            if (audio)
            {
                args.AddRange(new[]
                {
                    // The format is known, so skip the seconds FFmpeg would spend analysing it.
                    "-probesize", "32", "-analyzeduration", "0",
                    "-f", "s16le",
                    "-ar", AudioTimeline.SampleRate.ToString(CultureInfo.InvariantCulture),
                    "-ac", AudioTimeline.Channels.ToString(CultureInfo.InvariantCulture),
                    "-i", "pipe:0",
                });
            }

            // Aspect-ratio-preserving scale + letterbox pad guarantees exact
            // even output dimensions across 16:9, 16:10, and ultrawide screens.
            args.Add("-vf");
            args.Add(
                $"scale={quality.Width}:{quality.Height}:force_original_aspect_ratio=decrease:flags=bicubic," +
                $"pad={quality.Width}:{quality.Height}:(ow-iw)/2:(oh-ih)/2:black," +
                $"fps={quality.Fps},format=yuv420p");
            args.Add("-c:v");
            args.Add(encoder);
            AddEncoderOptions(args, encoder);
            args.Add("-b:v");
            args.Add(quality.VideoBitrate);
            args.Add("-maxrate");
            args.Add(quality.VideoBitrate);
            args.Add("-bufsize");
            args.Add(DoubleBitrate(quality.VideoBitrate));
            args.Add("-r");
            args.Add(quality.Fps.ToString(CultureInfo.InvariantCulture));
            args.Add("-g");
            args.Add((quality.Fps * 2).ToString(CultureInfo.InvariantCulture)); // 2-second keyframe interval

            if (audio)
            {
                args.Add("-map"); args.Add("0:v:0");
                args.Add("-map"); args.Add("1:a:0");
                args.Add("-c:a"); args.Add("aac");
                args.Add("-b:a"); args.Add("160k");
            }
            else
            {
                args.Add("-an");
            }

            args.Add("-f");
            args.Add("flv");
            args.Add("-flvflags");
            args.Add("no_duration_filesize");
            args.Add(target);
            return args;
        }

        private static string DoubleBitrate(string bitrate)
        {
            if (bitrate != null && bitrate.EndsWith("k", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(bitrate.Substring(0, bitrate.Length - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbps))
            {
                return (kbps * 2).ToString(CultureInfo.InvariantCulture) + "k";
            }
            return bitrate;
        }

        /// <summary>
        /// Finds ffmpeg: next to the host (Store-bundled), in the current
        /// directory, in C:\ffmpeg\bin, and finally on PATH.
        /// </summary>
        public static string FindFfmpeg()
        {
            var candidates = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
                Path.Combine(Directory.GetCurrentDirectory(), "ffmpeg.exe"),
                @"C:\ffmpeg\bin\ffmpeg.exe",
            };

            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string dir in pathVar.Split(Path.PathSeparator))
            {
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    candidates.Add(Path.Combine(dir.Trim(), "ffmpeg.exe"));
                }
            }

            return candidates.FirstOrDefault(File.Exists);
        }
    }
}
