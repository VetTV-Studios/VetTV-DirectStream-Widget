using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace DirectStreamWidget
{
    /// <summary>
    /// Settings page. Persists DefaultRtmp, AutoReconnect, SaveKey, and
    /// PreferredFps in LocalSettings for Widget1 and StreamerHost.
    /// </summary>
    public sealed partial class SettingsWidget : Page
    {
        private readonly ApplicationDataContainer _settings = ApplicationData.Current.LocalSettings;

        public SettingsWidget()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            DefaultRtmpBox.Text = _settings.Values["DefaultRtmp"] as string ?? string.Empty;
            AutoReconnectCheck.IsChecked = !(_settings.Values["AutoReconnect"] is bool ar) || ar;
            SaveKeyCheck.IsChecked = !(_settings.Values["SaveKey"] is bool sk) || sk;
            FpsBox.SelectedIndex = (_settings.Values["PreferredFps"] is int fps && fps == 30) ? 1 : 0;
            SavedText.Text = string.Empty;
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            int previousFps = _settings.Values["PreferredFps"] is int oldFps ? oldFps : 60;
            int newFps = FpsBox.SelectedIndex == 1 ? 30 : 60;

            _settings.Values["DefaultRtmp"] = DefaultRtmpBox.Text?.Trim() ?? string.Empty;
            _settings.Values["AutoReconnect"] = AutoReconnectCheck.IsChecked == true;
            bool saveKey = SaveKeyCheck.IsChecked == true;
            _settings.Values["SaveKey"] = saveKey;
            _settings.Values["PreferredFps"] = newFps;
            if (newFps != previousFps)
            {
                _settings.Values["PreferredFpsDirty"] = true;
            }

            if (!saveKey)
            {
                StreamingService.ClearStreamKey();
            }

            SavedText.Text = "Saved.";
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            if (Frame != null)
            {
                if (Frame.CanGoBack)
                {
                    Frame.GoBack();
                }
                else
                {
                    Frame.Navigate(typeof(Widget1));
                }
            }
        }
    }
}
