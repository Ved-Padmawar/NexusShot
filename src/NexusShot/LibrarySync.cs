using NexusShot.Core;
using NexusShot.Platform;
using NexusShot.Views;

namespace NexusShot;

/// <summary>
/// Keeps the history true to the save folder, and the text index true to the history: watches the folder,
/// scans it on a worker, and queues captures whose text is unread. All state changes on the UI thread.
/// </summary>
internal sealed class LibrarySync : IDisposable
{
    private readonly Storage _storage;
    private readonly AppSettings _settings;
    private readonly List<ScreenshotHistoryItem> _history;
    private readonly TextIndex _texts;
    private readonly MainWindow _main;
    private readonly CapturePipeline _pipeline;
    private readonly TextIndexer _indexer;
    private readonly HistorySync _sync = new();

    private FolderWatcher? _watcher;
    private string? _watchedFolder;
    private bool _disposed;

    public LibrarySync(Storage storage, AppSettings settings, List<ScreenshotHistoryItem> history, TextIndex texts,
        MainWindow main, CapturePipeline pipeline)
    {
        _storage = storage;
        _settings = settings;
        _history = history;
        _texts = texts;
        _main = main;
        _pipeline = pipeline;
        _indexer = new TextIndexer(settings, (path, version, language, text) => main.Post(() => Indexed(path, version, language, text)));
    }

    /// <summary>Watches the save folder, and scans it once: the watcher sees only later changes.</summary>
    public void Start()
    {
        Watch();
        Sync();
    }

    /// <summary>Follows the save folder if it moved, and reads text if that was just turned on.</summary>
    public void SettingsChanged()
    {
        ReadNewText();
        if (!string.Equals(_watchedFolder, _settings.ScreenshotFolder, StringComparison.OrdinalIgnoreCase)) Start();
    }

    private void Watch()
    {
        _watcher?.Dispose();
        _watchedFolder = _settings.ScreenshotFolder;
        _watcher = new FolderWatcher(_settings.ScreenshotFolder, Sync);
    }

    /// <summary>Reconciles the history with the save folder. The watcher fires on a background thread,
    /// so the work is posted to the UI thread rather than mutating the list under a frame drawing it.</summary>
    private void Sync()
    {
        _main.Post(() =>
        {
            if (_disposed || !_sync.TryBegin()) return;
            _ = Scan(_settings.ScreenshotFolder, _history.Select(item => item.FilePath).ToArray(), _sync.Versions());
        });
    }

    private async Task Scan(string folder, string[] known, Dictionary<string, FileVersion> versions)
    {
        HistoryScan? scan = null;
        try { scan = await Task.Run(() => HistoryScanner.Scan(folder, known, versions)); }
        catch (Exception exception) { Log.Error("history.scan_failed", exception); }
        _main.Post(() =>
        {
            if (_disposed) return;
            var stale = !string.Equals(folder, _settings.ScreenshotFolder, StringComparison.OrdinalIgnoreCase);
            var result = _sync.Complete(_history, scan, stale, File.Exists, FileVersion.Read);
            foreach (var path in result.Removed)
            {
                _main.ForgetMissingCapture(path);
                _pipeline.ForgetCapture(path);
            }
            foreach (var (item, version) in result.Refreshed)
            {
                _main.DropCacheIfStale(item.FilePath, version);
                _pipeline.RefreshExistingPreview(item);
            }
            if (result.Changed)
            {
                _main.SweepDecoded();
                _storage.SaveHistory(_history);
                _main.Invalidate();
            }
            _main.SweepExpired();
            ReadNewText();
            if (result.ScanAgain) Sync();
        });
    }

    /// <summary>Forgets the text of captures that are gone - with reading off too, or it would outlive
    /// the image - then queues every capture whose text is unread or out of date, newest first.
    /// Goes by the last scan's versions: reading them here held the UI for one disk read per capture.</summary>
    private void ReadNewText()
    {
        if (_texts.Retain(_history.Select(item => item.FilePath))) _storage.SaveTextIndex(_texts);
        if (!_settings.FindTextInCaptures) return;
        foreach (var item in _history)
            if (_sync.VersionOf(item.FilePath) is { } version && !_texts.IsCurrent(item.FilePath, version, _settings.OcrLanguage))
                _indexer.Enqueue(item.FilePath);
    }

    /// <summary>Saved at most every few seconds while a backlog is read, and at exit.</summary>
    private DateTime _textsSaved;

    /// <summary>Stores a finished read, unless settings changed or the capture was deleted meanwhile:
    /// a late read would bring back text the delete removed.</summary>
    private void Indexed(string path, FileVersion version, string? language, string text)
    {
        if (_disposed || !_settings.FindTextInCaptures || language != _settings.OcrLanguage
            || !_history.Any(item => string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase))) return;
        _texts.Set(path, version, language, text);
        if (text.Length > 0) _main.Invalidate();
        if (DateTime.UtcNow - _textsSaved < TimeSpan.FromSeconds(10)) return;
        _textsSaved = DateTime.UtcNow;
        _storage.SaveTextIndex(_texts);
    }

    public void Dispose()
    {
        _disposed = true;
        _watcher?.Dispose();
        _indexer.Dispose();
    }
}
