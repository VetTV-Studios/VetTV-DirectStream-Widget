using System;
using System.Text.RegularExpressions;

namespace StreamerHost
{
    /// <summary>
    /// Pure helper functions for RTMP URL construction, stream-key redaction,
    /// diagnostic filtering, and auto-reconnect backoff.
    /// </summary>
    public static class StreamHelpers
    {
        public static readonly int[] ReconnectBackoffSeconds = { 2, 5, 10, 20, 30 };

        public static int MaxReconnectAttempts => ReconnectBackoffSeconds.Length;

        public static int GetReconnectDelaySeconds(int attemptIndex)
        {
            if (attemptIndex < 0) return ReconnectBackoffSeconds[0];
            if (attemptIndex >= ReconnectBackoffSeconds.Length)
            {
                return ReconnectBackoffSeconds[ReconnectBackoffSeconds.Length - 1];
            }
            return ReconnectBackoffSeconds[attemptIndex];
        }

        public static string BuildTargetUrl(string rawUrl, string rawKey)
        {
            string url = (rawUrl ?? string.Empty).Trim();
            string key = (rawKey ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(url))
            {
                throw new ArgumentException("Enter an RTMP or RTMPS ingest URL before starting the stream.", nameof(rawUrl));
            }

            if (!url.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Ingest URL must start with rtmp:// or rtmps://.", nameof(rawUrl));
            }

            if (string.IsNullOrEmpty(key))
            {
                return url;
            }

            foreach (string placeholder in new[] { "{stream_key}", "{key}" })
            {
                if (url.IndexOf(placeholder, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return Regex.Replace(
                        url,
                        Regex.Escape(placeholder),
                        _ => key,
                        RegexOptions.IgnoreCase);
                }
            }

            return url.TrimEnd('/') + "/" + key;
        }

        public static string RedactSecrets(string text, string target, string baseUrl, string key)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string sanitized = text;
            if (!string.IsNullOrEmpty(target))
            {
                sanitized = sanitized.Replace(target, "[redacted RTMP target]", StringComparison.OrdinalIgnoreCase);
            }
            if (!string.IsNullOrEmpty(key))
            {
                sanitized = sanitized.Replace(key, "[redacted]", StringComparison.Ordinal);
                string escaped = Uri.EscapeDataString(key);
                if (!string.Equals(escaped, key, StringComparison.Ordinal))
                {
                    sanitized = sanitized.Replace(escaped, "[redacted]", StringComparison.OrdinalIgnoreCase);
                }
            }
            if (!string.IsNullOrEmpty(baseUrl))
            {
                sanitized = sanitized.Replace(baseUrl, "[redacted RTMP URL]", StringComparison.OrdinalIgnoreCase);
            }
            return sanitized;
        }

        /// <summary>
        /// Reads the wall-clock time of the first desktop frame from FFmpeg's
        /// "Duration: N/A, start: 1766179638.123456, bitrate: ..." line.
        /// </summary>
        public static bool TryParseCaptureStart(string text, out DateTime startUtc)
        {
            startUtc = default;
            Match match = Regex.Match(text ?? string.Empty, @"^\s*Duration: .*\bstart: (\d{9,11}\.\d+)");
            if (!match.Success)
            {
                return false;
            }
            double seconds = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            startUtc = DateTime.UnixEpoch.AddSeconds(seconds);
            return true;
        }

        public static bool IsUsefulDiagnostic(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            if (text.Contains("passing through packet", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(text, @"\bframe=\s*\d+", RegexOptions.IgnoreCase))
            {
                return false;
            }

            return Regex.IsMatch(
                text,
                @"\b(error|failed|warning|denied|refused|rejected|invalid|timeout|handshake|publish|rtmp)\b",
                RegexOptions.IgnoreCase) ||
                text.Contains("Starting connection attempt", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Successfully connected", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Input #", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Output #", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Stream mapping:", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(text, @"^\s*Stream #\d+:\d+: (Video|Audio):", RegexOptions.IgnoreCase);
        }
    }
}
