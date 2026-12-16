using System;
using System.Linq;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace DirectStreamWidget
{
    /// <summary>
    /// Main Xbox Game Bar widget page.
    /// Persists platform, per-platform custom URLs, quality, encoder, audio
    /// toggles, and mixer v2 gains in LocalSettings, keeps the stream key in
    /// Windows PasswordVault, and honors PreferredFps + AutoReconnect from Settings.
    /// </summary>
    public sealed partial class Widget1 : Page
    {
        private const int MaxVisibleLogLines = 300;
        private const string PlatformUrlPrefix = "PlatformUrl:";

        private readonly StreamingService _streamer = new StreamingService();
        private readonly ApplicationDataContainer _settings = ApplicationData.Current.LocalSettings;
        private DispatcherTimer _statsTimer;
        private DateTimeOffset _liveSince;
        private bool _isLive;
        private bool _isReconnecting;
        private bool _isBusy;
        private bool _stopPending;
        private bool _initialized;
        private bool _suppressSettingWrites;

        public Widget1()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            _streamer.LogReceived += msg => AppendLog(msg);
            _streamer.StatusChanged += OnStreamerStatusChanged;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_initialized)
            {
                ApplyPreferredFpsIfNeeded();
                return;
            }

            _suppressSettingWrites = true;
            try
            {
                PlatformBox.ItemsSource = PlatformPresets.All;
                string selectedPlatform = ChatOverlayState.SelectedPlatform;
                PlatformPreset preset = PlatformPresets.All.FirstOrDefault(
                    item => item.Name.Equals(selectedPlatform, StringComparison.OrdinalIgnoreCase));
                PlatformBox.SelectedItem = preset ?? PlatformPresets.VetTV;

                ApplyUrlForPreset(PlatformBox.SelectedItem as PlatformPreset, allowDefaultOverride: true);

                bool saveKey = !(_settings.Values["SaveKey"] is bool b) || b;
                if (saveKey)
                {
                    StreamKeyBox.Password = StreamingService.LoadStreamKey();
                }

                RestoreComboSelection(QualityBox, "SelectedQuality");
                ApplyPreferredFpsIfNeeded();
                RestoreComboSelection(EncoderBox, "SelectedEncoder");

                if (_settings.Values["DesktopAudio"] is bool desktopAudio)
                {
                    DesktopAudioCheck.IsChecked = desktopAudio;
                }
                if (_settings.Values["MicAudio"] is bool micAudio)
                {
                    MicAudioCheck.IsChecked = micAudio;
                }
                if (_settings.Values["MuteMic"] is bool muteMic)
                {
                    MuteMicCheck.IsChecked = muteMic;
                }

                GameVolumeSlider.Value = SavedVolumePercent("GameVolume");
                MicVolumeSlider.Value = SavedVolumePercent("MicVolume");
                UpdateVolumeLabels();
            }
            finally
            {
                _suppressSettingWrites = false;
                _initialized = true;
            }

            _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _statsTimer.Tick += OnStatsTick;
            _statsTimer.Start();
        }

        private void RestoreComboSelection(ComboBox box, string settingKey)
        {
            string saved = _settings.Values[settingKey] as string;
            if (string.IsNullOrWhiteSpace(saved))
            {
                return;
            }

            for (int i = 0; i < box.Items.Count; i++)
            {
                ComboBoxItem item = box.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Content as string, saved, StringComparison.OrdinalIgnoreCase))
                {
                    box.SelectedIndex = i;
                    return;
                }
            }
        }

        private void ApplyPreferredFpsIfNeeded()
        {
            if (_isLive || _isReconnecting)
            {
                return;
            }

            if (!(_settings.Values["PreferredFps"] is int preferredFps))
            {
                return;
            }

            // Only auto-adjust if no explicit quality has been saved, or if the
            // user explicitly updated PreferredFps from SettingsWidget.
            bool fpsUpdated = _settings.Values["PreferredFpsDirty"] is bool dirty && dirty;
            bool hasSavedQuality = !string.IsNullOrWhiteSpace(_settings.Values["SelectedQuality"] as string);
            if (!fpsUpdated && hasSavedQuality)
            {
                return;
            }

            string currentLabel = (QualityBox.SelectedItem as ComboBoxItem)?.Content as string ?? "1080p60 - 6000k";
            string resolutionPrefix = "1080p";
            if (currentLabel.StartsWith("720p", StringComparison.OrdinalIgnoreCase)) resolutionPrefix = "720p";
            else if (currentLabel.StartsWith("1440p", StringComparison.OrdinalIgnoreCase)) resolutionPrefix = "1440p";

            string targetPrefix = resolutionPrefix + preferredFps;
            for (int i = 0; i < QualityBox.Items.Count; i++)
            {
                ComboBoxItem item = QualityBox.Items[i] as ComboBoxItem;
                string label = item?.Content as string;
                if (label != null && label.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    QualityBox.SelectedIndex = i;
                    _settings.Values["SelectedQuality"] = label;
                    break;
                }
            }
            _settings.Values["PreferredFpsDirty"] = false;
        }

        private void ApplyUrlForPreset(PlatformPreset preset, bool allowDefaultOverride)
        {
            if (preset == null)
            {
                return;
            }

            if (!string.IsNullOrEmpty(preset.IngestUrl))
            {
                string defaultUrl = allowDefaultOverride ? _settings.Values["DefaultRtmp"] as string : null;
                if (preset == PlatformPresets.VetTV && !string.IsNullOrWhiteSpace(defaultUrl))
                {
                    RtmpUrlBox.Text = defaultUrl;
                }
                else
                {
                    RtmpUrlBox.Text = preset.IngestUrl;
                }
                RtmpUrlBox.PlaceholderText = preset.IngestUrl;
                return;
            }

            // Per-channel ingest platforms (Kick, Rumble, Custom): load that
            // platform's own saved URL instead of leaking a previous preset's URL.
            string savedForPlatform = _settings.Values[PlatformUrlPrefix + preset.Name] as string;
            if (!string.IsNullOrWhiteSpace(savedForPlatform))
            {
                RtmpUrlBox.Text = savedForPlatform;
            }
            else if (allowDefaultOverride && preset == PlatformPresets.Custom &&
                     !string.IsNullOrWhiteSpace(_settings.Values["DefaultRtmp"] as string))
            {
                RtmpUrlBox.Text = _settings.Values["DefaultRtmp"] as string;
            }
            else
            {
                RtmpUrlBox.Text = string.Empty;
            }

            if (preset.Name.StartsWith("Kick", StringComparison.OrdinalIgnoreCase))
            {
                RtmpUrlBox.PlaceholderText = "rtmps://fa723fc1b171.global-contribute.live-video.net/app";
            }
            else if (preset.Name.StartsWith("Rumble", StringComparison.OrdinalIgnoreCase))
            {
                RtmpUrlBox.PlaceholderText = "rtmp://live.rumble.com/live (paste from Rumble Studio)";
            }
            else
            {
                RtmpUrlBox.PlaceholderText = "rtmp:// or rtmps:// ingest URL";
            }
        }

        private void OnPlatformChanged(object sender, SelectionChangedEventArgs e)
        {
            PlatformPreset preset = PlatformBox.SelectedItem as PlatformPreset;
            if (preset == null)
            {
                return;
            }

            _suppressSettingWrites = true;
            try
            {
                ApplyUrlForPreset(preset, allowDefaultOverride: false);
            }
            finally
            {
                _suppressSettingWrites = false;
            }

            ChatOverlayState.SetSelectedPlatform(preset.Name);
        }

        private void OnRtmpUrlChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressSettingWrites || !_initialized)
            {
                return;
            }

            PlatformPreset preset = PlatformBox.SelectedItem as PlatformPreset;
            if (preset != null && string.IsNullOrEmpty(preset.IngestUrl))
            {
                _settings.Values[PlatformUrlPrefix + preset.Name] = RtmpUrlBox.Text?.Trim() ?? string.Empty;
            }
        }

        private void OnSettingSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSettingWrites || !_initialized)
            {
                return;
            }

            string quality = (QualityBox.SelectedItem as ComboBoxItem)?.Content as string;
            if (!string.IsNullOrWhiteSpace(quality))
            {
                _settings.Values["SelectedQuality"] = quality;
            }

            string encoder = (EncoderBox.SelectedItem as ComboBoxItem)?.Content as string;
            if (!string.IsNullOrWhiteSpace(encoder))
            {
                _settings.Values["SelectedEncoder"] = encoder;
            }
        }

        private void OnAudioToggleChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressSettingWrites || !_initialized)
            {
                return;
            }

            _settings.Values["DesktopAudio"] = DesktopAudioCheck.IsChecked == true;
            _settings.Values["MicAudio"] = MicAudioCheck.IsChecked == true;
            _settings.Values["MuteMic"] = MuteMicCheck.IsChecked == true;
        }

        private async void OnStreamButtonClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                return;
            }

            if (_isLive || _isReconnecting || _stopPending)
            {
                SetBusy(true, "Stopping...");
                try
                {
                    bool stopped = await _streamer.StopAsync();
                    if (stopped)
                    {
                        _stopPending = false;
                        _isReconnecting = false;
                        SetStatus(false, "Idle", Color.FromArgb(255, 107, 101, 128));
                        SetStreamButtonState(isStopMode: false);
                    }
                    else
                    {
                        _stopPending = true;
                        SetStatus(false, "Stop not confirmed", Color.FromArgb(255, 255, 176, 32));
                        SetStreamButtonState(isStopMode: true);
                    }
                }
                finally
                {
                    SetBusy(false, null);
                }
                return;
            }

            string url = RtmpUrlBox.Text?.Trim();
            string key = StreamKeyBox.Password ?? string.Empty;
            if (string.IsNullOrWhiteSpace(url))
            {
                AppendLog("Enter an RTMP or RTMPS ingest URL (or pick a platform) first.");
                return;
            }
            if (!url.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase))
            {
                AppendLog("Ingest URL must start with rtmp:// or rtmps://.");
                return;
            }

            string quality = (QualityBox.SelectedItem as ComboBoxItem)?.Content as string ?? "1080p60 - 6000k";
            string encoder = (EncoderBox.SelectedItem as ComboBoxItem)?.Content as string ?? "Auto (NVENC/QSV/AMF/x264)";
            bool autoReconnect = !(_settings.Values["AutoReconnect"] is bool ar) || ar;

            bool saveKey = !(_settings.Values["SaveKey"] is bool sb) || sb;
            if (saveKey)
            {
                StreamingService.SaveStreamKey(key);
            }

            SetBusy(true, "Connecting...");
            SetStatus(false, "Connecting...", Color.FromArgb(255, 255, 176, 32));
            AppendLog("Connecting to streaming host...");

            bool started;
            try
            {
                started = await _streamer.StartAsync(
                    url, key, quality, encoder,
                    DesktopAudioCheck.IsChecked == true,
                    MicAudioCheck.IsChecked == true,
                    MuteMicCheck.IsChecked == true,
                    GameVolumeSlider.Value / 100.0,
                    MicVolumeSlider.Value / 100.0,
                    autoReconnect);
            }
            finally
            {
                SetBusy(false, null);
            }

            if (started)
            {
                _stopPending = false;
                _isReconnecting = false;
                SetStatus(true, "Sending (not confirmed)", Color.FromArgb(255, 255, 46, 85));
                SetStreamButtonState(isStopMode: true);
            }
            else
            {
                SetStatus(false, "Error - check log", Color.FromArgb(255, 229, 41, 76));
                SetStreamButtonState(isStopMode: false);
                await ShowFailureLogAsync();
            }
        }

        private void SetBusy(bool busy, string buttonLabel)
        {
            _isBusy = busy;
            StreamButton.IsEnabled = !busy;
            if (!string.IsNullOrEmpty(buttonLabel))
            {
                StreamButton.Content = buttonLabel;
            }
        }

        private void SetStreamButtonState(bool isStopMode)
        {
            StreamButton.Content = isStopMode ? "STOP STREAMING" : "START STREAMING";
            object styleKey = isStopMode ? "StopButton" : "PrimaryButton";
            if (Application.Current.Resources.TryGetValue(styleKey, out object styleObj) && styleObj is Style style)
            {
                StreamButton.Style = style;
            }
        }

        private void OnStreamerStatusChanged(string status)
        {
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                if (status == "Idle")
                {
                    _stopPending = false;
                    _isReconnecting = false;
                    SetStatus(false, "Idle", Color.FromArgb(255, 107, 101, 128));
                    SetStreamButtonState(isStopMode: false);
                }
                else if (status == "Reconnecting")
                {
                    _isReconnecting = true;
                    StatusLight.Fill = new SolidColorBrush(Color.FromArgb(255, 255, 176, 32));
                    StatusText.Text = "Reconnecting...";
                    SetStreamButtonState(isStopMode: true);
                }
                else if (status == "Live")
                {
                    _isReconnecting = false;
                    if (!_isLive)
                    {
                        _liveSince = DateTimeOffset.Now;
                    }
                    _isLive = true;
                    StatusLight.Fill = new SolidColorBrush(Color.FromArgb(255, 255, 46, 85));
                    StatusText.Text = "Sending (not confirmed)";
                    SetStreamButtonState(isStopMode: true);
                }
            });
        }

        private void SetStatus(bool live, string text, Color dotColor)
        {
            _isLive = live;
            if (live)
            {
                _liveSince = DateTimeOffset.Now;
            }
            StatusLight.Fill = new SolidColorBrush(dotColor);
            StatusText.Text = text;
            if (!live && !_isReconnecting)
            {
                StatsText.Text = string.Empty;
            }
        }

        private void OnStatsTick(object sender, object e)
        {
            StatsText.Text = (_isLive || _isReconnecting)
                ? (DateTimeOffset.Now - _liveSince).ToString(@"hh\:mm\:ss")
                : string.Empty;
        }

        private double SavedVolumePercent(string key)
        {
            if (_settings.Values[key] is int percent)
            {
                return Math.Max(0, Math.Min(100, percent));
            }
            return 100.0;
        }

        private void OnVolumeChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (GameVolumeSlider == null || MicVolumeSlider == null)
            {
                return;
            }
            if (!_suppressSettingWrites)
            {
                _settings.Values["GameVolume"] = (int)Math.Round(GameVolumeSlider.Value);
                _settings.Values["MicVolume"] = (int)Math.Round(MicVolumeSlider.Value);
            }
            UpdateVolumeLabels();
        }

        private void UpdateVolumeLabels()
        {
            if (GameVolumeText != null)
            {
                GameVolumeText.Text = ((int)Math.Round(GameVolumeSlider.Value)) + "%";
            }
            if (MicVolumeText != null)
            {
                MicVolumeText.Text = ((int)Math.Round(MicVolumeSlider.Value)) + "%";
            }
        }

        private void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            if (Frame != null)
            {
                Frame.Navigate(typeof(SettingsWidget));
            }
        }

        private void OnClearLogClick(object sender, RoutedEventArgs e)
        {
            LogBox.Text = string.Empty;
        }

        private void OnCopyLogClick(object sender, RoutedEventArgs e)
        {
            var data = new DataPackage();
            data.SetText(LogBox.Text ?? string.Empty);
            Clipboard.SetContent(data);
            AppendLog("Log copied to clipboard.");
        }

        private async System.Threading.Tasks.Task ShowFailureLogAsync()
        {
            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
            {
                var dialog = new ContentDialog
                {
                    Title = "Stream start failed - diagnostics",
                    Content = new ScrollViewer
                    {
                        MaxHeight = 360,
                        Content = new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(LogBox.Text)
                                ? "No diagnostic messages were received."
                                : LogBox.Text,
                            TextWrapping = TextWrapping.Wrap,
                            FontFamily = new FontFamily("Consolas"),
                            FontSize = 12
                        }
                    },
                    PrimaryButtonText = "Copy log",
                    CloseButtonText = "Close"
                };
                ContentDialogResult result = await dialog.ShowAsync();
                if (result == ContentDialogResult.Primary)
                {
                    var data = new DataPackage();
                    data.SetText(LogBox.Text ?? string.Empty);
                    Clipboard.SetContent(data);
                }
            });
        }

        private void AppendLog(string message)
        {
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                string safeMessage = message ?? string.Empty;
                string key = StreamKeyBox.Password;
                if (!string.IsNullOrEmpty(key))
                {
                    safeMessage = safeMessage.Replace(key, "[redacted]");
                }

                string entry = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + safeMessage + "\r\n";
                string current = LogBox.Text ?? string.Empty;
                int excessLines = current.Split(new[] { "\r\n" }, StringSplitOptions.None).Length -
                    MaxVisibleLogLines;
                if (excessLines > 0)
                {
                    int removeThrough = 0;
                    for (int i = 0; i < excessLines; i++)
                    {
                        int nextLine = current.IndexOf("\r\n", removeThrough, StringComparison.Ordinal);
                        if (nextLine < 0)
                        {
                            removeThrough = current.Length;
                            break;
                        }
                        removeThrough = nextLine + 2;
                    }
                    current = current.Substring(removeThrough);
                }

                LogBox.Text = current + entry;
                LogBox.Select(LogBox.Text.Length, 0);
            });
        }
    }
}
