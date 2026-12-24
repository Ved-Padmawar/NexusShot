using NexusShot.Core;
using NexusShot.Platform;
using NexusShot.Render;
using NexusShot.Views;

namespace NexusShot;

/// <summary>
/// Takes captures, one at a time: from the screen, after a countdown, or from the clipboard. Each result
/// goes to the <see cref="CapturePipeline"/>, or is read for its text.
///
/// The Library is deliberately *not* hidden first: NexusShot's own window is a legitimate thing to
/// capture, and a tool that ducks out of the way cannot screenshot itself.
/// </summary>
internal sealed class CaptureCoordinator(AppSettings settings, MainWindow main, CapturePipeline pipeline) : IDisposable
{
    /// <summary>True from the claim of the capture slot until the capture is filed.</summary>
    public bool Running { get; private set; }

    private bool _disposed;

    /// <summary>What Enter repeats in the next pick. This session only: a region from another day,
    /// or another monitor layout, is rarely the one wanted.</summary>
    private RectInt? _lastRegion;

    public void Capture(CaptureMode mode) => Capture(mode, PickerMode.Region);

    /// <summary>Picks something to read. The picker can still be switched to take an image instead.</summary>
    public void CaptureText() => Capture(CaptureMode.Region, PickerMode.Text);

    private void Capture(CaptureMode mode, PickerMode picker)
    {
        if (TryBegin()) Run(mode, picker);
    }

    /// <summary>Claims the one capture slot; false while a capture is under way.</summary>
    public bool TryBegin()
    {
        if (Running) return false;
        Running = true;
        return true;
    }

    /// <summary>Runs a forwarded or launch capture, for a caller that claimed the slot.</summary>
    public void Run(CaptureCommand capture)
    {
        switch (capture)
        {
            case CaptureCommand.Region: Run(CaptureMode.Region, PickerMode.Region); break;
            case CaptureCommand.Window: Run(CaptureMode.ActiveWindow, PickerMode.Region); break;
            case CaptureCommand.Screen: Run(CaptureMode.FullScreen, PickerMode.Region); break;
            case CaptureCommand.Text: Run(CaptureMode.Region, PickerMode.Text); break;
        }
    }

    /// <summary>Runs a capture that holds the slot. The picker, for a region capture, opens in
    /// <paramref name="picker"/>'s mode; its result is filed, or read when the picker ended in Text.</summary>
    private void Run(CaptureMode mode, PickerMode picker)
    {
        try
        {
            // Sampled before focus changes; a pointer drawn into a text capture would only hide letters.
            var cursor = settings.IncludeCursor && picker != PickerMode.Text;
            var app = settings.NameAfterApp ? ForegroundApp.Name() : null;
            DecodedImage pixels;
            if (mode == CaptureMode.FullScreen) pixels = ScreenCapture.CaptureFullScreen(cursor);
            else if (mode == CaptureMode.ActiveWindow) pixels = ScreenCapture.CaptureActiveWindow(cursor);
            else
            {
                if (RegionOverlay.Pick(cursor, Theme, _lastRegion, picker, settings.ShowMagnifier) is not { } picked)
                {
                    Running = false;
                    return;
                }
                _lastRegion = picked.Region;
                if (picked.Text)
                {
                    _ = FinishCaptureText(picked.Pixels, settings.OcrLanguage);
                    return;
                }
                pixels = picked.Pixels;
            }
            if (settings.ShutterSound) Shutter.Play();

            // "Copy only" means the clipboard is the whole result, whatever the auto-copy setting says.
            _ = FinishCapture(pixels, settings.ScreenshotFolder,
                settings.CopyToClipboardAutomatically || settings.AfterCapture == AfterCapture.CopyOnly,
                settings.CaptureFormat, app);
        }
        catch (Exception exception)
        {
            Running = false;
            Log.Error("capture.failed", exception, mode.ToString());
            UserFeedback.Error(main.Handle, "Could not capture the screen. Please retry.");
        }
    }

    /// <summary>The theme the pickers draw their accents in.</summary>
    private Theme Theme => SystemTheme.Resolve(settings.Theme, settings.Accent);

    private CountdownBadge? _countdown;

    /// <summary>Counts down, then captures in the default mode. Asking again while it counts
    /// cancels it.</summary>
    public void TimedCapture()
    {
        if (_countdown is not null)
        {
            _countdown.Cancel();
            return;
        }
        if (Running) return;

        _countdown = new CountdownBadge(settings.TimedCaptureSeconds);
        _countdown.Dismissed += () => _countdown = null;
        // Posted: Elapsed fires inside WM_DESTROY, too early for the region picker's own message loop.
        _countdown.Elapsed += () => main.Post(() => Capture(settings.DefaultCaptureMode));
        _countdown.Start();
    }

    /// <summary>Picks a region and copies the text in it. Nothing is saved and no card appears: the
    /// text is the result, and a notification says how much there was.</summary>
    private async Task FinishCaptureText(DecodedImage pixels, string? language)
    {
        var lines = 0;
        Exception? failure = null;
        try { lines = await MediaWorker.Run(() => TextRecognition.CopyText(pixels, language)); }
        catch (Exception exception) { failure = exception; }
        finally { pixels.Dispose(); }
        main.Post(() =>
        {
            Running = false;
            if (_disposed) return;
            if (failure is not null)
            {
                Log.Error("capture_text.failed", failure);
                UserFeedback.Error(main.Handle, failure is InvalidOperationException
                    ? failure.Message
                    : "Could not read the text in that area. Please retry.");
            }
            else UserFeedback.Info(main.Handle, lines == 0
                ? "No text found in that area."
                : $"Copied {lines} line{(lines == 1 ? "" : "s")} of text.");
        });
    }

    private async Task FinishCapture(DecodedImage pixels, string folder, bool autoCopy, ImageFormat format, string? app)
    {
        ScreenshotHistoryItem? item = null;
        Exception? failure = null;
        Exception? copyFailure = null;
        try
        {
            item = await MediaWorker.Run(() =>
            {
                var saved = CaptureStore.Save(pixels, folder, format, app);
                if (autoCopy)
                {
                    try { ClipboardImage.Copy(pixels, saved.FilePath); }
                    catch (Exception exception) { copyFailure = exception; }
                }
                return saved;
            });
        }
        catch (Exception exception) { failure = exception; }
        finally { pixels.Dispose(); }
        main.Post(() =>
        {
            Running = false;
            if (_disposed) return;
            if (failure is not null)
            {
                Log.Error("capture.failed", failure);
                UserFeedback.Error(main.Handle, "Could not save the capture. Check the save folder and available disk space.");
                return;
            }
            try { pipeline.Land(item!); }
            catch (Exception exception)
            {
                Log.Error("capture.preview_failed", exception);
                UserFeedback.Error(main.Handle, "The screenshot was saved, but its preview could not be opened.");
            }
            if (copyFailure is not null)
            {
                Log.Error("clipboard.copy", copyFailure);
                UserFeedback.Error(main.Handle, "The screenshot was saved, but copying failed. Please use Copy to retry.");
            }
        });
    }

    /// <summary>Copied image files open as they are; a copied image is filed in the save folder like
    /// a capture, so it has a name and a place in the Library, and opens in the editor.</summary>
    public void Paste()
    {
        ClipboardReader.Pasted? pasted;
        try { pasted = ClipboardReader.Read(); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException
            or System.Runtime.InteropServices.ExternalException)
        {
            Log.Error("paste.read", exception);
            UserFeedback.Error(main.Handle, "Could not read the clipboard. Please retry.");
            return;
        }

        if (pasted is null)
        {
            UserFeedback.Info(main.Handle, "There is no image on the clipboard to open.");
            return;
        }
        if (pasted.Image is not { } pixels)
        {
            pipeline.Open(pasted.Files);
            return;
        }
        _ = FilePasted(pixels, settings.ScreenshotFolder, settings.CaptureFormat);
    }

    private async Task FilePasted(DecodedImage pixels, string folder, ImageFormat format)
    {
        ScreenshotHistoryItem? item = null;
        try { item = await MediaWorker.Run(() => CaptureStore.Save(pixels, folder, format)); }
        catch (Exception exception) { Log.Error("paste.save", exception); }
        finally { pixels.Dispose(); }
        main.Post(() =>
        {
            if (_disposed) return;
            if (item is null) UserFeedback.Error(main.Handle, "Could not save the pasted image. Check the save folder and available disk space.");
            else pipeline.LandInEditor(item);
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _countdown?.Cancel();
    }
}
