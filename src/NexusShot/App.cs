using NexusShot.Core;
using NexusShot.Platform;
using NexusShot.Render;
using NexusShot.Views;

namespace NexusShot;

/// <summary>
/// The application.
///
/// A capture tool's real front end is the tray icon and the global hotkeys, not a window - so the
/// app owns those, and the main window is something it shows and hides. Closing the window does not
/// exit, or the shortcuts would die with it.
/// </summary>
public sealed class App : IDisposable
{
    private readonly Storage _storage = new();
    private readonly AppSettings _settings;
    private readonly List<ScreenshotHistoryItem> _history;

    private readonly MainWindow _main;
    private readonly TrayIcon _tray;
    private readonly Hotkeys _hotkeys;
    private readonly CapturePipeline _pipeline;
    private readonly CaptureCoordinator _captures;
    private readonly LibrarySync _sync;
    private readonly TextIndex _texts;

    public App()
    {
        _settings = _storage.LoadSettings();
        _history = _storage.LoadHistory();

        _history.RemoveAll(item => HistoryScanner.IsDeleted(item.FilePath));
        _texts = _storage.LoadTextIndex();

        _main = new MainWindow(_storage, _settings, _history) { Texts = _texts };
        _pipeline = new CapturePipeline(_storage, _settings, _history, _main);
        _captures = new CaptureCoordinator(_settings, _main, _pipeline);
        _sync = new LibrarySync(_storage, _settings, _history, _texts, _main, _pipeline);
        _main.CaptureRequested += _captures.Capture;
        _main.CaptureTextRequested += _captures.CaptureText;
        _main.PasteRequested += _captures.Paste;
        _main.CaptureDeleted += _pipeline.ForgetCapture;
        _main.TimedCaptureRequested += _captures.TimedCapture;
        _main.HotkeysChanged += ApplyHotkeys;
        _main.InstallRequested += InstallUpdate;
        _main.UnsavedEditors = () => _pipeline.UnsavedEditors;
        _main.RecordingChanged += SuspendHotkeys;

        var scale = Functions.GetDpiForWindow(_main.Handle) / 96.0;
        _main.ResizeClient((int)(1100 * scale), (int)(720 * scale));
        _main.Center();

        _tray = new TrayIcon(_main.Handle, "NexusShot", AppIcon.Small);
        UserFeedback.Tray = _tray;
        _hotkeys = new Hotkeys(_main.Handle);
        ApplyHotkeys();

        _main.SettingsChanged += OnSettingsChanged;
        _main.ThemeChanged += RethemeEditors;
        _sync.Start();
        _ = Task.Run(ExportRequest.ClearExpiredShares);

        // Rewrites a Run entry from an older build, which had no --startup flag.
        if (_settings.StartWithWindows) Startup.Set(true);
        SessionLifetime.RegisterCrashRestart();

        Log.Info("app.started", $"{_history.Count} captures");

        // The tray and hotkeys post to this window, so its WndProc is the app's message pump.
        _main.MessageIntercept = OnMessage;
    }

    /// <summary>Starts with what the launch asked for: the Library, a file in the editor, a capture,
    /// or - at sign-in - nothing but the tray.</summary>
    public void Run(LaunchRequest request)
    {
        if (request.ShowsLibrary) _main.Reveal();
        else _main.Post(() => Handle(request));

        _main.ScheduleUpdateChecks();

        using var application = new Application();
        application.Run();
    }

    /// <summary>The answer to a message that was ours, or null to leave it to the window.</summary>
    private long? OnMessage(uint message, long wParam, long lParam)
    {
        switch (message)
        {
            case SessionLifetime.WM_QUERYENDSESSION:
                return OnQueryEndSession();

            case SessionLifetime.WM_ENDSESSION:
                OnEndSession(ending: wParam != 0);
                return null;

            // Read now, while the sender's buffer lives; handled after returning, which frees the sender.
            case Platform.SingleInstance.WM_COPYDATA:
                return Platform.SingleInstance.ReadForwarded(lParam) is { } request && Accept(request)
                    ? Platform.SingleInstance.Accepted
                    : 0;

            case TrayIcon.WM_TRAY:
                OnTray(_tray.OnMessage(lParam));
                return 0;

            case Hotkeys.WM_HOTKEY:
                return OnHotkey(_hotkeys.Resolve(wParam)) ? 0 : null;
        }

        // Registered at run time, so not constants a switch can name. Zero means registration failed.
        if (message == 0) return null;

        // A second launch asking us to come to the front.
        if (message == Platform.SingleInstance.WM_SHOW_EXISTING)
        {
            _main.Reveal();
            return 0;
        }

        if (message == TrayIcon.WM_TASKBARCREATED)
        {
            _tray.Add();
            return 0;
        }
        return null;
    }

    /// <summary>Unsaved edits hold a shutdown: saving would overwrite files the user never chose to save.</summary>
    private long? OnQueryEndSession()
    {
        var unsaved = _pipeline.UnsavedEditors;
        if (unsaved == 0) return null;
        SessionLifetime.BlockEnd(_main.Handle, unsaved == 1 ? "An open editor has unsaved changes." : $"{unsaved} open editors have unsaved changes.");
        return 0;
    }

    /// <summary>No Exit runs when the session ends, so this writes out what it would.</summary>
    private void OnEndSession(bool ending)
    {
        SessionLifetime.AllowEnd(_main.Handle);
        if (!ending) return;
        SaveState();
        Log.Info("app.session_end");
    }

    private void OnTray(TrayIcon.Command command)
    {
        switch (command)
        {
            case TrayIcon.Command.CaptureRegion: _captures.Capture(CaptureMode.Region); break;
            case TrayIcon.Command.CaptureFullScreen: _captures.Capture(CaptureMode.FullScreen); break;
            case TrayIcon.Command.CaptureWindow: _captures.Capture(CaptureMode.ActiveWindow); break;
            case TrayIcon.Command.TimedCapture: _captures.TimedCapture(); break;
            case TrayIcon.Command.CaptureText: _captures.CaptureText(); break;
            case TrayIcon.Command.RestoreClosed: _pipeline.ToggleRestoreStrip(); break;
            case TrayIcon.Command.OpenMain: _main.Reveal(); break;
            case TrayIcon.Command.Exit: Exit(); break;
        }
    }

    /// <summary>False for a key that is not one of ours.</summary>
    private bool OnHotkey(HotkeyId? id)
    {
        switch (id)
        {
            case HotkeyId.CaptureRegion: _captures.Capture(CaptureMode.Region); return true;
            case HotkeyId.CaptureFullScreen: _captures.Capture(CaptureMode.FullScreen); return true;
            case HotkeyId.CaptureActiveWindow: _captures.Capture(CaptureMode.ActiveWindow); return true;
            case HotkeyId.OpenMainWindow: _main.Reveal(); return true;
            case HotkeyId.RestoreClosed: _pipeline.ToggleRestoreStrip(); return true;
            case HotkeyId.CaptureText: _captures.CaptureText(); return true;
            case HotkeyId.TimedCapture: _captures.TimedCapture(); return true;
            default: return false;
        }
    }

    /// <summary>Opens images in the editor: from Explorer, or handed over by a second launch.</summary>
    public void Open(IReadOnlyList<string> paths) => _pipeline.Open(paths);

    private void Handle(LaunchRequest request)
    {
        if (request.File is { } file) Open([file]);
        if (request.Capture is { } capture && _captures.TryBegin()) _captures.Run(capture);
    }

    /// <summary>Takes a forwarded request, answering whether it was taken. A capture claims the slot
    /// before the sender is answered, so one that would be dropped is refused instead.</summary>
    private bool Accept(LaunchRequest request)
    {
        if (request.Capture is { } capture)
        {
            if (!_captures.TryBegin()) return false;
            _main.Post(() => _captures.Run(capture));
        }
        if (request.File is { } file) _main.Post(() => Open([file]));
        return true;
    }

    private void Exit()
    {
        if (_captures.Running)
        {
            UserFeedback.Error(_main.Handle, "Please wait for the capture to finish before exiting.");
            return;
        }
        _pipeline.CloseEditors(FinishExit);
    }

    /// <summary>Closes the editors, saving or dropping their changes as the restart prompt chose, then
    /// hands over to the installer and exits so it can replace the running exe. The installer starts
    /// NexusShot again when it is done.</summary>
    private void InstallUpdate(string installer, bool saveEditors) => _pipeline.CloseEditors(saveEditors, () =>
    {
        try
        {
            Updater.Install(installer);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Error("update.install", exception, installer);
            _main.UpdateFailed(exception is InvalidDataException ? exception.Message : "the installer could not be started");
            return;
        }
        FinishExit();
    });

    private void FinishExit()
    {
        SaveState();
        Log.Info("app.exit");
        Functions.PostQuitMessage(0);
    }

    private void SaveState()
    {
        _storage.SaveHistory(_history);
        _storage.SaveSettings(_settings);
        _storage.SaveTextIndex(_texts);
    }

    /// <summary>Re-registers the global shortcuts, and tells the shell which ones another app owns
    /// so the settings pane can say so rather than leaving the user wondering.</summary>
    private void ApplyHotkeys() => _main.ReportHotkeyConflicts(_hotkeys.Apply(_settings));

    /// <summary>Drops the global shortcuts while a binding is being recorded. A registered key is
    /// delivered as WM_HOTKEY, never as a keystroke, so pressing the key you are rebinding would fire
    /// its action and never reach the recorder.</summary>
    private void SuspendHotkeys(bool recording)
    {
        if (recording) _hotkeys.UnregisterAll();
        else ApplyHotkeys();
    }

    private void OnSettingsChanged()
    {
        _main.SweepExpired();
        _sync.SettingsChanged();
    }

    /// <summary>Open editors follow the shell's theme rather than the one they were opened with.</summary>
    private void RethemeEditors() => _pipeline.RethemeEditors();

    public void Dispose()
    {
        // Detached first, so a late message cannot reach disposed hotkeys or a dead tray icon.
        _main.CaptureRequested -= _captures.Capture;
        _main.CaptureTextRequested -= _captures.CaptureText;
        _main.PasteRequested -= _captures.Paste;
        _main.CaptureDeleted -= _pipeline.ForgetCapture;
        _main.TimedCaptureRequested -= _captures.TimedCapture;
        _main.HotkeysChanged -= ApplyHotkeys;
        _main.RecordingChanged -= SuspendHotkeys;
        _main.SettingsChanged -= OnSettingsChanged;
        _main.ThemeChanged -= RethemeEditors;

        _captures.Dispose();
        _pipeline.Dispose();

        _sync.Dispose();
        _hotkeys.Dispose();
        UserFeedback.Tray = null;
        _tray.Dispose();
        _main.Dispose();
    }
}
