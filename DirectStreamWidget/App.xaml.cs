using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Gaming.XboxGameBar;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.AppService;
using Windows.ApplicationModel.Background;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace DirectStreamWidget
{
    /// <summary>
    /// Widget app entry point.
    ///
    /// Responsibilities beyond the original scaffold:
    ///  - OnBackgroundActivated hosts the "DirectStreamService" app service
    ///    declared in the manifest. The full-trust StreamerHost process
    ///    connects to it as a client; without this override nothing ever
    ///    received the host's connection (diagnosis item 9).
    ///  - EnsureHostLaunched starts StreamerHost via FullTrustProcessLauncher
    ///    the first time the widget is activated.
    /// </summary>
    public sealed partial class App : Application
    {
        private XboxGameBarWidget _mainWidget;
        private XboxGameBarWidget _settingsWidget;
        private XboxGameBarWidget _chatWidget;
        // The app service is a relay between two clients: the widget UI
        // (Role=Widget, StreamingService) and the full-trust host
        // (Role=Host, StreamerHost). Commands flow widget -> host;
        // Log/Status messages flow host -> widget.
        private AppServiceConnection _hostConnection;
        private AppServiceConnection _widgetConnection;
        private bool _hostLaunchAttempted;
        private TaskCompletionSource<bool> _hostRegistration =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public App()
        {
            InitializeComponent();
            Suspending += OnSuspending;
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            if (!(Window.Current.Content is Frame rootFrame))
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = rootFrame;
            }

            if (e.PrelaunchActivated == false)
            {
                if (rootFrame.Content == null)
                {
                    rootFrame.Navigate(typeof(Widget1), e.Arguments);
                }
                Window.Current.Activate();
            }
        }

        protected override async void OnActivated(IActivatedEventArgs args)
        {
            if (args.Kind == ActivationKind.Protocol &&
                args is IProtocolActivatedEventArgs protocolArgs &&
                protocolArgs.Uri.Scheme == "ms-gamebarwidget" &&
                args is XboxGameBarWidgetActivatedEventArgs widgetArgs)
            {
                if (widgetArgs.IsLaunchActivation)
                {
                    var rootFrame = new Frame();
                    rootFrame.NavigationFailed += OnNavigationFailed;
                    Window.Current.Content = rootFrame;

                    if (widgetArgs.AppExtensionId == "com.vettv.directstream")
                    {
                        await EnsureHostLaunchedAsync();
                        _mainWidget = new XboxGameBarWidget(
                            widgetArgs,
                            Window.Current.CoreWindow,
                            rootFrame);
                        _mainWidget.SettingsClicked += OnMainWidgetSettingsClicked;
                        Window.Current.CoreWindow.Closed += OnMainWidgetWindowClosed;
                        rootFrame.Navigate(typeof(Widget1));
                    }
                    else if (widgetArgs.AppExtensionId == "com.vettv.directstream.chat")
                    {
                        _chatWidget = new XboxGameBarWidget(
                            widgetArgs,
                            Window.Current.CoreWindow,
                            rootFrame);
                        rootFrame.Navigate(typeof(ChatOverlayWidget));
                    }
                    else if (widgetArgs.AppExtensionId == "DirectStreamSettings")
                    {
                        _settingsWidget = new XboxGameBarWidget(
                            widgetArgs,
                            Window.Current.CoreWindow,
                            rootFrame);
                        rootFrame.Navigate(typeof(SettingsWidget));
                    }

                    Window.Current.Activate();
                    return;
                }

                return;
            }

            base.OnActivated(args);
        }

        private async void OnMainWidgetSettingsClicked(XboxGameBarWidget sender, object args)
        {
            try
            {
                await sender.ActivateSettingsAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Xbox Game Bar settings activation failed: " + ex);
            }
        }

        /// <summary>
        /// Hosts the app service and relays between its two clients.
        /// Each client announces itself with { Command = "Register", Role = "Host" | "Widget" }.
        /// </summary>
        protected override void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        {
            base.OnBackgroundActivated(args);

            if (args.TaskInstance.TriggerDetails is AppServiceTriggerDetails appService)
            {
                // Every client gets its own task instance, so each needs its own deferral.
                BackgroundTaskDeferral deferral = args.TaskInstance.GetDeferral();
                var connection = appService.AppServiceConnection;
                connection.RequestReceived += OnAppServiceRequestReceived;
                connection.ServiceClosed += (_, __) => ForgetConnection(connection);
                args.TaskInstance.Canceled += (_, __) =>
                {
                    ForgetConnection(connection);
                    connection.Dispose();
                    deferral.Complete();
                };
            }
        }

        private async void OnAppServiceRequestReceived(
            AppServiceConnection sender, AppServiceRequestReceivedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var message = args.Request.Message;
                string command = message.TryGetValue("Command", out object c) ? c as string : null;

                if (command == "Register")
                {
                    string role = message.TryGetValue("Role", out object r) ? r as string : null;
                    if (role == "Host")
                    {
                        _hostConnection = sender;
                        _hostLaunchAttempted = true;
                        _hostRegistration.TrySetResult(true);
                    }
                    else if (role == "Widget") _widgetConnection = sender;
                    await args.Request.SendResponseAsync(
                        new Windows.Foundation.Collections.ValueSet
                        {
                            ["Status"] = "Registered",
                            // The host exits when this process does.
                            ["WidgetProcessId"] = Process.GetCurrentProcess().Id
                        });
                    return;
                }

                bool fromHost = sender == _hostConnection;

                if (!fromHost && (command == "Start" || command == "Stop" || command == "Ping"))
                {
                    // Widget -> host command. Forward it and return the host's reply.
                    if (_hostConnection == null)
                    {
                        await args.Request.SendResponseAsync(
                            new Windows.Foundation.Collections.ValueSet
                            {
                                ["Status"] = "Error",
                                ["Error"] = "Streaming host is not connected yet. Reopen the widget so StreamerHost can launch."
                            });
                        return;
                    }

                    try
                    {
                        var hostResponse = await _hostConnection.SendMessageAsync(message);
                        if (hostResponse.Status == AppServiceResponseStatus.Success &&
                            hostResponse.Message != null)
                        {
                            await args.Request.SendResponseAsync(hostResponse.Message);
                        }
                        else
                        {
                            await args.Request.SendResponseAsync(
                                new Windows.Foundation.Collections.ValueSet
                                {
                                    ["Status"] = "Error",
                                    ["Error"] = "The streaming host response failed (status = " +
                                        hostResponse.Status + ")."
                                });
                        }
                    }
                    catch (Exception ex)
                    {
                        await args.Request.SendResponseAsync(
                            new Windows.Foundation.Collections.ValueSet
                            {
                                ["Status"] = "Error",
                                ["Error"] = "The streaming host command failed: " + ex.Message
                            });
                    }
                    return;
                }

                if (fromHost && (message.ContainsKey("Log") || message.ContainsKey("Status")))
                {
                    // Host -> widget notification. Relay it; no response needed.
                    if (_widgetConnection != null)
                    {
                        await _widgetConnection.SendMessageAsync(message);
                    }
                    return;
                }
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>
        /// Drops one relay client. Only that client's state is cleared, so a late
        /// event from an old connection cannot disconnect its replacement.
        /// </summary>
        private void ForgetConnection(AppServiceConnection connection)
        {
            if (connection == _hostConnection)
            {
                _hostConnection = null;
                _hostLaunchAttempted = false;
                _hostRegistration.TrySetResult(false);
                _hostRegistration = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
            if (connection == _widgetConnection) _widgetConnection = null;
        }

        /// <summary>
        /// The user closed the Direct Stream widget (hiding Game Bar does not raise
        /// this). Nobody can press Stop any more, so end the stream and the host.
        /// </summary>
        private void OnMainWidgetWindowClosed(object sender, CoreWindowEventArgs e)
        {
            _mainWidget = null;
            AppServiceConnection host = _hostConnection;
            AppServiceConnection widget = _widgetConnection;
            if (host != null) ForgetConnection(host);
            if (widget != null) ForgetConnection(widget);

            // This window's dispatcher is going away, so finish on the thread pool.
            _ = Task.Run(async () =>
            {
                try
                {
                    if (host != null)
                    {
                        await host.SendMessageAsync(
                            new Windows.Foundation.Collections.ValueSet { ["Command"] = "Shutdown" });
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Sending Shutdown to the streaming host failed: " + ex);
                }
                finally
                {
                    widget?.Dispose();
                    host?.Dispose();
                }
            });
        }

        internal async Task<bool> EnsureHostLaunchedAsync()
        {
            if (_hostConnection != null)
            {
                return true;
            }

            if (_hostLaunchAttempted)
            {
                bool alreadyLaunched = await WaitForHostRegistrationAsync();
                if (!alreadyLaunched)
                {
                    _hostLaunchAttempted = false;
                }
                return alreadyLaunched;
            }
            _hostLaunchAttempted = true;

            try
            {
                // Executable path matches the windows.fullTrustProcess
                // extension in Package.appxmanifest.
                await FullTrustProcessLauncher.LaunchFullTrustProcessForCurrentAppAsync();
                bool registered = await WaitForHostRegistrationAsync();
                if (!registered)
                {
                    _hostLaunchAttempted = false;
                }
                return registered;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Streaming host launch failed: " + ex);
                _hostLaunchAttempted = false;
                return false;
            }
        }

        private async Task<bool> WaitForHostRegistrationAsync()
        {
            if (_hostConnection != null)
            {
                return true;
            }

            Task<bool> registrationTask = _hostRegistration.Task;
            Task completed = await Task.WhenAny(
                registrationTask,
                Task.Delay(TimeSpan.FromSeconds(5)));
            return completed == registrationTask &&
                await registrationTask &&
                _hostConnection != null;
        }

        private void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            deferral.Complete();
        }
    }
}
