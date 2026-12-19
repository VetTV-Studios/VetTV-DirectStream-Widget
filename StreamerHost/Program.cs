using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StreamerHost;
using Windows.ApplicationModel.AppService;
using Windows.Foundation.Collections;
using Windows.Security.Authorization.AppCapabilityAccess;

// StreamerHost - full-trust companion process for the Direct Stream widget.
//
// Launched by the widget via FullTrustProcessLauncher (see the
// windows.fullTrustProcess extension in Package.appxmanifest). It connects to
// the "DirectStreamService" app service hosted by the widget process, registers
// itself with Role=Host, and handles Start/Stop/Ping commands relayed from the
// widget UI. All FFmpeg capture, hardware encoder probing, audio mixing, and
// auto-reconnect happen here, never in the sandboxed UWP widget process.

var serviceConnection = new AppServiceConnection
{
    AppServiceName = "DirectStreamService",
    PackageFamilyName = Windows.ApplicationModel.Package.Current.Id.FamilyName
};

var appServiceExit = new ManualResetEventSlim(false);
var sessionLock = new SemaphoreSlim(1, 1);
Process ffmpegProcess = null;
ChildProcessJob ffmpegJob = null;
TaskCompletionSource<bool> ffmpegExited = null;
CancellationTokenSource reconnectCts = null;
bool stopRequested = false;
string cachedAutoEncoder = null;
AppServiceConnection connection = serviceConnection;
string logPath = null;

void CancelReconnectLoop()
{
    CancellationTokenSource cts = reconnectCts;
    reconnectCts = null;
    if (cts != null)
    {
        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }
}

async Task StopFfmpegAsync(bool userRequested = true)
{
    if (userRequested)
    {
        stopRequested = true;
        CancelReconnectLoop();
    }

    Process process = ffmpegProcess;
    ChildProcessJob job = ffmpegJob;
    TaskCompletionSource<bool> exitSignal = ffmpegExited;
    ffmpegProcess = null;
    ffmpegJob = null;
    ffmpegExited = null;

    if (process == null)
    {
        job?.Dispose();
        return;
    }

    try
    {
        if (!process.HasExited)
        {
            process.Kill(true);
            if (!process.WaitForExit(5000))
            {
                throw new TimeoutException("FFmpeg did not exit after the stop request.");
            }
        }
        if (exitSignal != null &&
            await Task.WhenAny(exitSignal.Task, Task.Delay(TimeSpan.FromSeconds(5))) != exitSignal.Task)
        {
            throw new TimeoutException("FFmpeg exited, but its shutdown was not confirmed.");
        }
    }
    finally
    {
        job?.Dispose();
        process.Dispose();
    }
}

void WriteLocalLog(string text)
{
    string line = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + text;
    Debug.WriteLine(line);
    try
    {
        if (logPath == null)
        {
            logPath = Path.Combine(
                Windows.Storage.ApplicationData.Current.LocalFolder.Path,
                "StreamerHost.log");
        }
        File.AppendAllText(logPath, line + Environment.NewLine);
    }
    catch (Exception ex)
    {
        Debug.WriteLine("Writing StreamerHost.log failed: " + ex.Message);
    }
}

async Task SendToWidget(ValueSet message)
{
    try
    {
        await connection.SendMessageAsync(message);
    }
    catch (Exception ex)
    {
        WriteLocalLog("Sending a host notification failed: " + ex.Message);
    }
}

async Task LogAsync(string text)
{
    WriteLocalLog(text);
    await SendToWidget(new ValueSet { ["Log"] = text });
}

string RunAndCapture(string exe, IEnumerable<string> arguments, int timeoutMs, out int exitCode)
{
    var psi = new ProcessStartInfo(exe)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    foreach (string arg in arguments)
    {
        psi.ArgumentList.Add(arg);
    }

    using var proc = Process.Start(psi);
    if (proc == null)
    {
        throw new InvalidOperationException("Could not start ffmpeg to inspect its capabilities.");
    }
    // A probe can hang in a GPU driver; never let it outlive this process.
    using var probeJob = new ChildProcessJob();
    probeJob.Assign(proc);

    Task<string> stdout = proc.StandardOutput.ReadToEndAsync();
    Task<string> stderr = proc.StandardError.ReadToEndAsync();
    if (!proc.WaitForExit(timeoutMs))
    {
        try { proc.Kill(true); } catch { }
        throw new TimeoutException("Timed out while querying ffmpeg capabilities.");
    }
    Task.WaitAll(stdout, stderr);
    exitCode = proc.ExitCode;
    return stdout.Result + Environment.NewLine + stderr.Result;
}

List<string> ListCompiledEncoders(string ffmpeg)
{
    string output = RunAndCapture(ffmpeg, new[] { "-hide_banner", "-encoders" }, 15000, out _);
    return FfmpegArgs.AutoEncoderPriority
        .Where(e => output.Contains(e, StringComparison.Ordinal))
        .ToList();
}

bool TestEncoderWorks(string ffmpeg, string encoder)
{
    // Software libx264 needs no GPU driver check once listed in -encoders.
    if (string.Equals(encoder, "libx264", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    try
    {
        var probeArgs = new[]
        {
            "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", "color=c=black:s=256x144:d=0.04",
            "-frames:v", "1",
            "-c:v", encoder,
            "-f", "null", "-"
        };
        RunAndCapture(ffmpeg, probeArgs, 6000, out int exitCode);
        return exitCode == 0;
    }
    catch (Exception ex)
    {
        WriteLocalLog($"Hardware encoder probe for {encoder} failed: {ex.Message}");
        return false;
    }
}

async Task<string> ResolveWorkingEncoderAsync(string ffmpeg, string requested)
{
    if (!FfmpegArgs.IsAutoEncoder(requested))
    {
        return FfmpegArgs.ResolveEncoder(requested, null);
    }

    if (!string.IsNullOrEmpty(cachedAutoEncoder))
    {
        return cachedAutoEncoder;
    }

    List<string> compiled = ListCompiledEncoders(ffmpeg);
    foreach (string candidate in FfmpegArgs.AutoEncoderPriority)
    {
        if (!compiled.Contains(candidate))
        {
            continue;
        }

        if (TestEncoderWorks(ffmpeg, candidate))
        {
            cachedAutoEncoder = candidate;
            await LogAsync("Auto encoder detected: " + candidate);
            return candidate;
        }

        WriteLocalLog("Encoder " + candidate + " is compiled in FFmpeg but unavailable on this GPU; checking next.");
    }

    cachedAutoEncoder = "libx264";
    await LogAsync("No hardware H.264 encoder available; using libx264 (CPU).");
    return cachedAutoEncoder;
}

async Task<List<string>> ListAudioDevicesAsync()
{
    try
    {
        // Audio drivers can hang, so do not let one block going live forever.
        return await Task.Run(AudioInputs.List).WaitAsync(TimeSpan.FromSeconds(10));
    }
    catch (Exception ex)
    {
        await LogAsync("Audio-device discovery failed; continuing without audio: " + ex.Message);
        return new List<string>();
    }
}

// Settles Windows' microphone permission before going live. Left to the real FFmpeg
// launch, an unanswered or declined prompt looks like a failed RTMP connection.
async Task<bool> EnsureMicrophoneAccessAsync(string ffmpeg, string mic)
{
    var capability = AppCapability.Create("microphone");
    if (capability.CheckAccess() == AppCapabilityAccessStatus.UserPromptRequired)
    {
        await LogAsync("Windows is asking for microphone access. Choose Yes to include your mic.");
        try
        {
            // Opening the device is what makes Windows show the prompt; this returns once it is answered.
            await Task.Run(() => RunAndCapture(
                ffmpeg,
                new[] { "-hide_banner", "-f", "dshow", "-i", "audio=" + mic, "-t", "0.1", "-f", "null", "-" },
                45000,
                out _));
        }
        catch (TimeoutException)
        {
            WriteLocalLog("The microphone prompt was not answered in time.");
        }
    }

    AppCapabilityAccessStatus access = capability.CheckAccess();
    if (access == AppCapabilityAccessStatus.Allowed)
    {
        return true;
    }
    await LogAsync(
        "Streaming without your microphone: Windows access is off (" + access + "). " +
        "Turn it on in Windows Settings > Privacy & security > Microphone, then restart the stream.");
    return false;
}

async Task<bool> LaunchFfmpegOnceAsync(
    string ffmpeg,
    QualityPreset quality,
    string encoder,
    IReadOnlyList<string> audioDevices,
    IReadOnlyList<double> audioVolumes,
    string url,
    string key,
    string target,
    bool autoReconnect)
{
    var args = FfmpegArgs.Build(quality, encoder, audioDevices, audioVolumes, target);
    await LogAsync("Starting FFmpeg (" + encoder + ", " + quality.Label + "); waiting for RTMP output to open.");

    await StopFfmpegAsync(userRequested: false);
    var outputReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var processExited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var job = new ChildProcessJob();
    var psi = new ProcessStartInfo(ffmpeg)
    {
        RedirectStandardError = true,
        // Never redirect stdout without consuming it, or FFmpeg can deadlock if the pipe fills.
        RedirectStandardOutput = false,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    foreach (string arg in args)
    {
        psi.ArgumentList.Add(arg);
    }

    var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
    bool streamOpened = false;

    process.ErrorDataReceived += async (_, e) =>
    {
        if (!string.IsNullOrWhiteSpace(e.Data))
        {
            string diagnostic = StreamHelpers.RedactSecrets(e.Data, target, url, key);
            if (diagnostic.Contains("Output #0, flv,", StringComparison.OrdinalIgnoreCase))
            {
                streamOpened = true;
                outputReady.TrySetResult(true);
            }
            if (StreamHelpers.IsUsefulDiagnostic(diagnostic))
            {
                await LogAsync(diagnostic);
            }
        }
    };

    process.Exited += (_, _) =>
    {
        int code = -1;
        try
        {
            code = process.ExitCode;
            WriteLocalLog("ffmpeg exited with code " + code + ".");
        }
        catch (InvalidOperationException)
        {
            WriteLocalLog("ffmpeg exited.");
        }

        outputReady.TrySetResult(false);
        processExited.TrySetResult(true);

        bool shouldReconnect = autoReconnect && streamOpened && !stopRequested;
        if (shouldReconnect)
        {
            _ = RunReconnectLoopAsync(ffmpeg, quality, encoder, audioDevices, audioVolumes, url, key, target);
        }
        else if (!stopRequested)
        {
            _ = SendToWidget(new ValueSet { ["Status"] = "Idle" });
        }
    };

    bool processStarted = false;
    try
    {
        processStarted = process.Start();
        if (!processStarted)
        {
            throw new InvalidOperationException("FFmpeg process did not start.");
        }
        job.Assign(process);
        ffmpegProcess = process;
        ffmpegJob = job;
        ffmpegExited = processExited;
        WriteLocalLog("ffmpeg process started with PID " + process.Id + ".");
        process.BeginErrorReadLine();
    }
    catch
    {
        if (processStarted)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                }
            }
            catch (Exception cleanupException)
            {
                WriteLocalLog("Cleaning up FFmpeg after startup failed: " + cleanupException.Message);
            }
        }
        job.Dispose();
        process.Dispose();
        if (ReferenceEquals(ffmpegProcess, process))
        {
            ffmpegProcess = null;
            ffmpegJob = null;
            ffmpegExited = null;
        }
        throw;
    }

    Task completed = await Task.WhenAny(outputReady.Task, Task.Delay(TimeSpan.FromSeconds(20)));
    if (completed != outputReady.Task)
    {
        await StopFfmpegAsync(userRequested: false);
        throw new TimeoutException(
            "FFmpeg did not open the RTMP output within 20 seconds. Check the log for connection errors and verify the ingest URL.");
    }

    if (!await outputReady.Task)
    {
        throw new InvalidOperationException(
            "FFmpeg exited before opening the RTMP output. Check the log for details.");
    }

    return true;
}

async Task RunReconnectLoopAsync(
    string ffmpeg,
    QualityPreset quality,
    string encoder,
    IReadOnlyList<string> audioDevices,
    IReadOnlyList<double> audioVolumes,
    string url,
    string key,
    string target)
{
    CancelReconnectLoop();
    var cts = new CancellationTokenSource();
    reconnectCts = cts;
    CancellationToken token = cts.Token;

    await SendToWidget(new ValueSet { ["Status"] = "Reconnecting" });

    for (int attempt = 0; attempt < StreamHelpers.MaxReconnectAttempts; attempt++)
    {
        if (stopRequested || token.IsCancellationRequested)
        {
            return;
        }

        int delaySeconds = StreamHelpers.GetReconnectDelaySeconds(attempt);
        await LogAsync(
            $"Stream interrupted. Auto-reconnecting in {delaySeconds}s " +
            $"(attempt {attempt + 1}/{StreamHelpers.MaxReconnectAttempts})...");

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (stopRequested || token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await sessionLock.WaitAsync(token);
            try
            {
                if (stopRequested || token.IsCancellationRequested)
                {
                    return;
                }
                await LaunchFfmpegOnceAsync(
                    ffmpeg, quality, encoder, audioDevices, audioVolumes,
                    url, key, target, autoReconnect: true);
            }
            finally
            {
                sessionLock.Release();
            }

            await LogAsync("Auto-reconnect succeeded; RTMP output reopened.");
            await SendToWidget(new ValueSet { ["Status"] = "Live" });
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            string safe = StreamHelpers.RedactSecrets(ex.Message, target, url, key);
            await LogAsync($"Reconnect attempt {attempt + 1} failed: {safe}");
        }
    }

    if (!stopRequested)
    {
        await LogAsync("Auto-reconnect exhausted all attempts. Returning to Idle.");
        await SendToWidget(new ValueSet { ["Status"] = "Idle" });
    }
}

async Task<ValueSet> HandleStart(ValueSet message)
{
    WriteLocalLog("Received Start command.");
    await sessionLock.WaitAsync();
    try
    {
        stopRequested = false;
        CancelReconnectLoop();
        return await HandleStartCore(message);
    }
    catch (Exception ex)
    {
        string key = message.TryGetValue("StreamKey", out object keyValue) ? keyValue as string ?? string.Empty : string.Empty;
        string url = message.TryGetValue("RtmpUrl", out object urlValue) ? urlValue as string ?? string.Empty : string.Empty;
        string error = StreamHelpers.RedactSecrets(ex.Message, null, url, key);
        await LogAsync("Starting the stream failed: " + error);
        return new ValueSet { ["Status"] = "Error", ["Error"] = error };
    }
    finally
    {
        sessionLock.Release();
    }
}

async Task<ValueSet> HandleStartCore(ValueSet message)
{
    string ffmpeg = FfmpegArgs.FindFfmpeg();
    if (ffmpeg == null)
    {
        return new ValueSet
        {
            ["Status"] = "Error",
            ["Error"] = "ffmpeg.exe not found. Reinstall from Microsoft Store or place ffmpeg.exe next to StreamerHost.exe / on PATH."
        };
    }

    string GetString(string key) =>
        message.TryGetValue(key, out object v) ? v as string ?? string.Empty : string.Empty;
    bool GetBool(string key, bool defaultValue = false) =>
        message.TryGetValue(key, out object v) && v is bool b ? b : defaultValue;
    double GetVolume(string key)
    {
        if (!message.TryGetValue(key, out object v)) return 1.0;
        double value;
        if (v is double d) value = d;
        else if (v is float f) value = f;
        else if (v is int i) value = i;
        else return 1.0;
        if (double.IsNaN(value) || value < 0.0) return 0.0;
        return value > 2.0 ? 2.0 : value;
    }

    string url = GetString("RtmpUrl").Trim();
    string key = GetString("StreamKey").Trim();
    string target = StreamHelpers.BuildTargetUrl(url, key);

    var quality = QualityPresets.Resolve(GetString("Quality"));
    string requestedEncoder = GetString("Encoder");
    string encoder = await ResolveWorkingEncoderAsync(ffmpeg, requestedEncoder);
    bool autoReconnect = GetBool("AutoReconnect", defaultValue: true);

    var audioDevices = new List<string>();
    var audioVolumes = new List<double>();
    double gameVolume = GetVolume("GameVolume");
    double micVolume = GetVolume("MicVolume");
    var availableAudio = await ListAudioDevicesAsync();
    if (GetBool("DesktopAudio") && availableAudio.Contains(
            FfmpegArgs.DesktopAudioDevice,
            StringComparer.OrdinalIgnoreCase))
    {
        audioDevices.Add(FfmpegArgs.DesktopAudioDevice);
        audioVolumes.Add(gameVolume);
    }
    else if (GetBool("DesktopAudio"))
    {
        await LogAsync(
            "Desktop/game audio is enabled, but FFmpeg cannot see the virtual-audio-capturer device. " +
            "Streaming without desktop audio; install a compatible virtual audio capture device.");
    }
    if (GetBool("MicAudio"))
    {
        string mic = availableAudio.FirstOrDefault(d =>
            !string.Equals(d, FfmpegArgs.DesktopAudioDevice, StringComparison.OrdinalIgnoreCase));
        if (mic != null)
        {
            if (await EnsureMicrophoneAccessAsync(ffmpeg, mic))
            {
                audioDevices.Add(mic);
                audioVolumes.Add(micVolume);
                await LogAsync("Using microphone input: " + mic);
            }
        }
        else
        {
            await LogAsync("Mic requested but no microphone device was found by FFmpeg; streaming without mic.");
        }
    }

    try
    {
        await LaunchFfmpegOnceAsync(
            ffmpeg, quality, encoder, audioDevices, audioVolumes,
            url, key, target, autoReconnect);

        await LogAsync("RTMP output opened; FFmpeg is sending encoded data. The streaming platform must still confirm the broadcast.");
        return new ValueSet { ["Status"] = "Started", ["Encoder"] = encoder };
    }
    catch (Exception ex) when (FfmpegArgs.IsAutoEncoder(requestedEncoder) && encoder != "libx264")
    {
        // Hardware encoder failed at startup even after probe; fall back to x264 once.
        string safe = StreamHelpers.RedactSecrets(ex.Message, target, url, key);
        await LogAsync($"Hardware encoder {encoder} failed ({safe}); falling back to libx264 (CPU).");
        cachedAutoEncoder = "libx264";
        await LaunchFfmpegOnceAsync(
            ffmpeg, quality, "libx264", audioDevices, audioVolumes,
            url, key, target, autoReconnect);
        await LogAsync("RTMP output opened with libx264 fallback.");
        return new ValueSet { ["Status"] = "Started", ["Encoder"] = "libx264" };
    }
}

serviceConnection.RequestReceived += async (sender, args) =>
{
    var deferral = args.GetDeferral();
    try
    {
        string command = args.Request.Message.TryGetValue("Command", out object c) ? c as string : null;
        if (command == "Start")
        {
            var result = await HandleStart(args.Request.Message);
            await args.Request.SendResponseAsync(result);
        }
        else if (command == "Stop")
        {
            await sessionLock.WaitAsync();
            try
            {
                await StopFfmpegAsync(userRequested: true);
                WriteLocalLog("Stop command completed; FFmpeg publisher terminated.");
                await args.Request.SendResponseAsync(new ValueSet { ["Status"] = "Stopped" });
                await SendToWidget(new ValueSet { ["Status"] = "Idle" });
            }
            catch (Exception ex)
            {
                WriteLocalLog("Stopping FFmpeg failed: " + ex.Message);
                await args.Request.SendResponseAsync(new ValueSet
                {
                    ["Status"] = "Error",
                    ["Error"] = ex.Message
                });
            }
            finally
            {
                sessionLock.Release();
            }
        }
        else if (command == "Shutdown")
        {
            WriteLocalLog("The widget was closed; shutting down.");
            try
            {
                await args.Request.SendResponseAsync(new ValueSet { ["Status"] = "OK" });
            }
            finally
            {
                appServiceExit.Set();
            }
        }
        else if (command == "Ping")
        {
            await args.Request.SendResponseAsync(new ValueSet { ["Status"] = "OK" });
        }
    }
    finally
    {
        deferral.Complete();
    }
};

async Task ExitWithWidgetAsync(int widgetProcessId)
{
    try
    {
        using Process widget = Process.GetProcessById(widgetProcessId);
        await widget.WaitForExitAsync();
        WriteLocalLog("The widget process ended.");
    }
    catch (ArgumentException)
    {
        WriteLocalLog("The widget process had already ended.");
    }
    catch (Exception ex)
    {
        WriteLocalLog("Watching the widget process failed: " + ex.Message);
        return;
    }
    appServiceExit.Set();
}

serviceConnection.ServiceClosed += (_, _) => appServiceExit.Set();

WriteLocalLog("StreamerHost starting. App service name: DirectStreamService.");
var openStatus = await serviceConnection.OpenAsync();
WriteLocalLog("App service OpenAsync status: " + openStatus + ".");
if (openStatus != AppServiceConnectionStatus.Success)
{
    WriteLocalLog("Could not connect to the widget app service; exiting.");
    return;
}

// Announce this process as the host side of the relay.
var registration = await serviceConnection.SendMessageAsync(new ValueSet
{
    ["Command"] = "Register",
    ["Role"] = "Host"
});
WriteLocalLog("Host registration response: " + registration.Status + ".");

// Windows does not reliably raise ServiceClosed when the widget process dies, which
// left this process (and any live stream) running with no way to stop it.
if (registration.Message != null &&
    registration.Message.TryGetValue("WidgetProcessId", out object widgetPid) && widgetPid is int pid)
{
    _ = ExitWithWidgetAsync(pid);
}
else
{
    WriteLocalLog("The widget did not report its process ID; relying on ServiceClosed to exit.");
}

appServiceExit.Wait();
WriteLocalLog("Stopping StreamerHost.");
try
{
    await StopFfmpegAsync(userRequested: true);
}
catch (Exception ex)
{
    WriteLocalLog("Stopping ffmpeg after app-service close failed: " + ex.Message);
}
