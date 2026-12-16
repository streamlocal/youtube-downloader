using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YouTubeDownloader;

public enum TransferPhase
{
    Connecting,
    Resuming,
    Downloading,
    Saving,
    Cancelling,
    Interrupted,
    Complete,
    Cancelled,
    Failed
}

public sealed class TransferDisplay : INotifyPropertyChanged
{
    private TransferPhase _phase;
    private double? _bytes;
    private double? _total;
    private double? _fraction;
    private double? _speed;
    private double? _eta;
    private string? _track;
    private IReadOnlyList<double> _samples = [];
    private string? _detail;
    private long _lastSampleTick;
    private readonly List<double> _sampleBuffer = [];

    public TransferDisplay(TransferPhase phase, double? bytes = null, double? fraction = null, string? detail = null)
    {
        _phase = phase;
        _bytes = bytes;
        _fraction = fraction;
        _detail = detail;
    }

    public TransferPhase Phase
    {
        get => _phase;
        set { if (SetField(ref _phase, value)) NotifyDerived(); }
    }

    public double? Bytes
    {
        get => _bytes;
        set { if (SetField(ref _bytes, value)) NotifyDerived(); }
    }

    public double? Total
    {
        get => _total;
        set { if (SetField(ref _total, value)) NotifyDerived(); }
    }

    public double? Fraction
    {
        get => _fraction;
        set { if (SetField(ref _fraction, value)) NotifyDerived(); }
    }

    public double? Speed
    {
        get => _speed;
        set { if (SetField(ref _speed, value)) NotifyDerived(); }
    }

    public double? Eta
    {
        get => _eta;
        set { if (SetField(ref _eta, value)) NotifyDerived(); }
    }

    public string? Track
    {
        get => _track;
        set { if (SetField(ref _track, value)) NotifyDerived(); }
    }

    public IReadOnlyList<double> Samples
    {
        get => _samples;
        private set
        {
            _samples = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSpeedTrend));
        }
    }

    public string? Detail
    {
        get => _detail;
        set { if (SetField(ref _detail, value)) NotifyDerived(); }
    }

    public bool IsComplete => Phase == TransferPhase.Complete;
    public bool IsDownloading => Phase == TransferPhase.Downloading;
    public bool ShowProgressBar => Phase is TransferPhase.Connecting or TransferPhase.Resuming or TransferPhase.Downloading or TransferPhase.Saving;
    public bool IsDeterminate => Phase == TransferPhase.Downloading && Fraction.HasValue;
    public bool HasSpeedTrend => Phase == TransferPhase.Downloading && Samples.Count > 1;
    public string PercentText => Phase == TransferPhase.Downloading && Fraction is double f ? $"{(int)(f * 100)}%" : "";

    public string Title => Phase switch
    {
        TransferPhase.Connecting => "Connecting to YouTube…",
        TransferPhase.Resuming => "Resuming download…",
        TransferPhase.Downloading => Track ?? "Downloading",
        TransferPhase.Saving => "Saving video…",
        TransferPhase.Cancelling => "Cancelling…",
        TransferPhase.Interrupted => "Download interrupted",
        TransferPhase.Complete => "Download complete",
        TransferPhase.Cancelled => "Download cancelled",
        TransferPhase.Failed => "Download failed",
        _ => ""
    };

    public string MetricsText
    {
        get
        {
            if (Phase != TransferPhase.Downloading) return "";
            var metrics = new List<string>();
            if (Bytes is double b)
            {
                if (Total is double t)
                    metrics.Add($"{DisplayFormatter.Bytes(b)} of {DisplayFormatter.Bytes(t)}");
                else
                    metrics.Add($"{DisplayFormatter.Bytes(b)} downloaded");
            }
            if (Speed is double sp)
            {
                metrics.Add($"{DisplayFormatter.Bytes(sp)}/s");
            }
            if (Eta is double e && DisplayFormatter.RemainingTime(e) is { } rem)
            {
                metrics.Add($"{rem} left");
            }
            return string.Join("   ·   ", metrics);
        }
    }

    public string SecondaryText
    {
        get
        {
            if (Phase == TransferPhase.Downloading) return "";
            string? size = Bytes is double b
                ? Phase switch
                {
                    TransferPhase.Interrupted or TransferPhase.Resuming => DisplayFormatter.Bytes(b) + " saved",
                    TransferPhase.Complete => DisplayFormatter.Bytes(b),
                    _ => null
                }
                : null;
            var parts = new[] { size, Detail }.Where(p => !string.IsNullOrEmpty(p));
            return string.Join("  ·  ", parts);
        }
    }

    public void Receive(TransferProgress update)
    {
        _phase = TransferPhase.Downloading;
        _bytes = update.Bytes;
        _total = update.Total;
        if (update.Fraction is double next)
        {
            _fraction = Math.Max(_fraction ?? 0, Math.Min(0.99, next));
        }
        _speed = update.Speed;
        _eta = update.Eta;
        _track = update.Track;

        long now = Stopwatch.GetTimestamp();
        if (update.Speed is double sp && (_lastSampleTick == 0 || Stopwatch.GetElapsedTime(_lastSampleTick, now).TotalSeconds >= 0.3))
        {
            _sampleBuffer.Add(sp);
            if (_sampleBuffer.Count > 24) _sampleBuffer.RemoveAt(0);
            _lastSampleTick = now;
            _samples = _sampleBuffer.ToArray();
            OnPropertyChanged(nameof(Samples));
            OnPropertyChanged(nameof(HasSpeedTrend));
        }

        OnPropertyChanged(nameof(Phase));
        OnPropertyChanged(nameof(Bytes));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(Fraction));
        OnPropertyChanged(nameof(Speed));
        OnPropertyChanged(nameof(Eta));
        OnPropertyChanged(nameof(Track));
        NotifyDerived();
    }

    private void NotifyDerived()
    {
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(ShowProgressBar));
        OnPropertyChanged(nameof(IsDeterminate));
        OnPropertyChanged(nameof(HasSpeedTrend));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(MetricsText));
        OnPropertyChanged(nameof(SecondaryText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record QualityChoice(string Key, string DisplayTitle, Quality Model);

public sealed partial class DownloaderViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly CompletionNotifications _notifications = new();
    private readonly string _sessionDir;
    private readonly string _settingsFile;
    private readonly string _recoveryRoot;
    private readonly SynchronizationContext _uiContext;

    private Dictionary<string, string>? _environment;
    private ToolProcess? _lookup;
    private CancellationTokenSource? _pendingLookupCts;
    private CancellationTokenSource? _thumbnailCts;
    private string? _videoUrl;
    private ResumeStore? _store;
    private TransferJob? _transfer;
    private string? _savedFile;
    private string? _restartQualityKey;
    private bool _quitting;
    private AppSettings _settings;

    private string _destination;
    private string _input = "";
    private Video? _video;
    private ImageSource? _thumbnailImage;
    private IReadOnlyList<QualityChoice> _qualityChoices = [];
    private string _qualityKey = "";
    private bool _isLookingUp;
    private string? _linkError;
    private TransferDisplay? _status;
    private bool _isTransferring;
    private SavedTransfer? _interrupted;
    private string? _recoveryError;
    private bool _dropTargeted;

    public DownloaderViewModel()
    {
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _sessionDir = Path.Combine(Path.GetTempPath(), $"yt-downloader-{Guid.NewGuid():D}");
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDataDir = Path.Combine(localAppData, "YouTube Downloader");
        _settingsFile = Path.Combine(appDataDir, "settings.json");
        _recoveryRoot = appDataDir;

        _settings = LoadSettings(_settingsFile);
        var downloads = GetDownloadsFolder();
        _destination = !string.IsNullOrWhiteSpace(_settings.Destination)
            ? _settings.Destination
            : downloads;
    }

    public string Destination
    {
        get => _destination;
        private set
        {
            if (SetField(ref _destination, value))
            {
                OnPropertyChanged(nameof(FolderDisplayName));
                OnPropertyChanged(nameof(FolderTooltip));
            }
        }
    }

    public string ActiveFolder => Interrupted?.Folder ?? Destination;

    public string FolderDisplayName
    {
        get
        {
            var trimmed = ActiveFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? ActiveFolder : name;
        }
    }

    public string FolderTooltip => "Download folder · " + ActiveFolder;

    public string Input
    {
        get => _input;
        private set => SetField(ref _input, value);
    }

    public Video? Video
    {
        get => _video;
        private set
        {
            if (SetField(ref _video, value))
            {
                OnPropertyChanged(nameof(HasVideo));
                OnPropertyChanged(nameof(VideoSubtitle));
                OnPropertyChanged(nameof(CanDownload));
            }
        }
    }

    public bool HasVideo => Video is not null;

    public string VideoSubtitle
    {
        get
        {
            if (Video is null) return "";
            var parts = new List<string> { Video.Author };
            if (Video.Duration is double d) parts.Add(DisplayFormatter.Duration(d));
            return string.Join("  ·  ", parts);
        }
    }

    public ImageSource? ThumbnailImage
    {
        get => _thumbnailImage;
        private set => SetField(ref _thumbnailImage, value);
    }

    public IReadOnlyList<QualityChoice> QualityChoices
    {
        get => _qualityChoices;
        private set => SetField(ref _qualityChoices, value);
    }

    public string QualityKey
    {
        get => _qualityKey;
        set
        {
            if (SetField(ref _qualityKey, value))
            {
                OnPropertyChanged(nameof(CanDownload));
            }
        }
    }

    public bool IsLookingUp
    {
        get => _isLookingUp;
        private set => SetField(ref _isLookingUp, value);
    }

    public string? LinkError
    {
        get => _linkError;
        private set => SetField(ref _linkError, value);
    }

    public TransferDisplay? Status
    {
        get => _status;
        private set
        {
            if (_status is not null) _status.PropertyChanged -= StatusPropertyChanged;
            if (SetField(ref _status, value))
            {
                if (_status is not null) _status.PropertyChanged += StatusPropertyChanged;
                OnPropertyChanged(nameof(HasStatus));
                OnPropertyChanged(nameof(ShowRevealButton));
                OnPropertyChanged(nameof(IsCancelEnabled));
            }
        }
    }

    private void StatusPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TransferDisplay.Phase))
        {
            OnPropertyChanged(nameof(ShowRevealButton));
            OnPropertyChanged(nameof(IsCancelEnabled));
        }
    }

    public bool HasStatus => Status is not null;

    public bool IsTransferring
    {
        get => _isTransferring;
        private set
        {
            if (SetField(ref _isTransferring, value))
            {
                NotifyLockAndButtons();
            }
        }
    }

    public SavedTransfer? Interrupted
    {
        get => _interrupted;
        private set
        {
            if (SetField(ref _interrupted, value))
            {
                NotifyLockAndButtons();
                OnPropertyChanged(nameof(FolderDisplayName));
                OnPropertyChanged(nameof(FolderTooltip));
            }
        }
    }

    public string? RecoveryError
    {
        get => _recoveryError;
        private set
        {
            if (SetField(ref _recoveryError, value))
            {
                OnPropertyChanged(nameof(CanDownload));
            }
        }
    }

    public bool DropTargeted
    {
        get => _dropTargeted;
        set
        {
            var effective = value && !EditingLocked;
            SetField(ref _dropTargeted, effective);
        }
    }

    public bool EditingLocked => IsTransferring || Interrupted is not null;
    public bool EditingEnabled => !EditingLocked;
    public bool ShowInterruptedActions => !IsTransferring && Interrupted is not null;
    public bool ShowStartOverButton => ShowInterruptedActions && Interrupted!.RestartRequired;
    public bool ShowResumeButton => ShowInterruptedActions && !Interrupted!.RestartRequired;
    public bool ShowIdleActions => !IsTransferring && Interrupted is null;
    public bool ShowRevealButton => ShowIdleActions && Status?.Phase == TransferPhase.Complete;
    public bool IsCancelEnabled => IsTransferring && Status?.Phase != TransferPhase.Cancelling;
    public bool CanDownload => SelectedQuality is not null && RecoveryError is null;

    public Quality? SelectedQuality => Video?.Options.FirstOrDefault(o => o.Key == QualityKey);

    public WindowBounds? SavedWindowBounds => _settings.WindowBounds;

    public event Action? RequestShutdown;

    public void Initialize(Action? startVerification = null)
    {
#if VERIFY
        bool isTesting = Environment.GetEnvironmentVariable("DOWNLOADER_TEST_DIRECTORY") is not null;
#else
        bool isTesting = false;
#endif
        if (!isTesting)
        {
            _notifications.Register();
        }

        LoadRecovery();
        if (isTesting)
        {
            startVerification?.Invoke();
        }
    }

    public void SaveWindowBounds(double left, double top, double width, double height)
    {
#if VERIFY
        if (Environment.GetEnvironmentVariable("DOWNLOADER_TEST_DIRECTORY") is not null) return;
#endif
        _settings = _settings with { WindowBounds = new WindowBounds(left, top, width, height) };
        PersistSettings();
    }

    public void SetDestination(string directory)
    {
        if (EditingLocked) return;
        Destination = directory;
        _settings = _settings with { Destination = directory };
        PersistSettings();
    }

    public bool TryBeginClose()
    {
        if (_transfer is null) return true;
        _quitting = true;
        _transfer.Process?.Stop();
        return false;
    }

    public void CleanupOnClosed()
    {
        _pendingLookupCts?.Cancel();
        _pendingLookupCts?.Dispose();
        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _lookup?.Stop();
        _store?.Dispose();
        try
        {
            if (Directory.Exists(_sessionDir))
            {
                Directory.Delete(_sessionDir, recursive: true);
            }
        }
        catch { }
    }

    public void Paste(string? clipboardText)
    {
        if (EditingLocked) return;
        if (string.IsNullOrWhiteSpace(clipboardText))
        {
            LinkError = "The clipboard is empty.";
            return;
        }
        SetInput(clipboardText, immediately: true);
    }

    public void HandleDrop(string? droppedText)
    {
        if (EditingLocked) return;
        if (droppedText is null || Normalize(droppedText.Trim()) is not { } url)
        {
            LinkError = "Drop a link to a single YouTube video or Short.";
            return;
        }
        SetInput(url, immediately: true);
    }

    public void SetInput(string text, bool immediately = false)
    {
        if (EditingLocked) return;
        if (text == _input && !immediately) return;

        _restartQualityKey = null;
        Input = text;
        LinkError = null;
        ClearLookup();
        Status = null;
        _savedFile = null;

        var value = text.Trim();
        if (string.IsNullOrEmpty(value)) return;

        if (immediately)
        {
            Inspect(value);
        }
        else
        {
            var cts = new CancellationTokenSource();
            _pendingLookupCts = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(350, cts.Token).ConfigureAwait(false);
                    _uiContext.Post(_ =>
                    {
                        if (!cts.IsCancellationRequested)
                        {
                            Inspect(value);
                        }
                    }, null);
                }
                catch (OperationCanceledException) { }
            });
        }
    }

    public void SubmitLink()
    {
        if (Video is not null || IsLookingUp) return;
        SetInput(Input, immediately: true);
    }

    public void RevealFile()
    {
        if (_savedFile is not null && File.Exists(_savedFile))
        {
            CompletionNotifications.RevealInExplorer(_savedFile, Destination);
        }
        else
        {
            CompletionNotifications.RevealInExplorer(Destination, Destination);
        }
    }

    public void Cancel()
    {
        if (_transfer is null || _transfer.Cancelled) return;
        _transfer.Cancelled = true;
        if (Status is not null) Status.Phase = TransferPhase.Cancelling;
        _transfer.Process?.Stop();
    }

    public void Resume()
    {
        if (_transfer is not null || Interrupted is not { } record || record.RestartRequired) return;
        Start(record, resuming: true);
    }

    public void Discard()
    {
        if (_transfer is not null || Interrupted is not { } record || _store is null) return;
        try
        {
            _store.Clear(record);
            Interrupted = null;
            Status = new TransferDisplay(TransferPhase.Cancelled);
        }
        catch (Exception ex)
        {
            ShowInterrupted(record, "Couldn’t remove the saved download. " + ex.Message);
        }
    }

    public void Restart()
    {
        if (Interrupted is not { } record || !record.RestartRequired) return;
        Discard();
        if (Interrupted is not null) return;
        SetInput(record.Url, immediately: true);
        if (IsLookingUp) _restartQualityKey = record.QualityKey;
    }

    public void Download()
    {
        if (EditingLocked || Video is null || _videoUrl is null || SelectedQuality is not { } selected) return;
        Start(new SavedTransfer
        {
            Id = Guid.NewGuid(),
            Folder = Destination,
            Video = Video,
            QualityKey = selected.Key
        }, resuming: false);
    }

    private void LoadRecovery()
    {
        try
        {
            var directory = _recoveryRoot;
#if VERIFY
            if (Environment.GetEnvironmentVariable("DOWNLOADER_TEST_DIRECTORY") is { } testFolder)
            {
                directory = Path.Combine(testFolder, "recovery");
            }
#endif
            var store = new ResumeStore(directory);
            _store = store;
            var record = store.Load();
            if (record is null || record.Quality is not { } quality) return;

            Destination = record.Folder;
            Input = record.Url;
            _videoUrl = record.Url;
            SetVideo(record.Video, quality.Key);

            if (record.Save is { } checkpoint &&
                checkpoint.Target(record.Folder) is { } target &&
                FileIdentity.FromPath(target) == checkpoint.Identity)
            {
                try
                {
                    store.Clear(record);
                    ShowCompleted(target, record.Folder);
                }
                catch
                {
                    ShowInterrupted(record, "The video was saved. Resume to finish cleaning up the partial files.");
                }
            }
            else
            {
                ShowInterrupted(record);
            }
        }
        catch (Exception ex)
        {
            RecoveryError = ex.Message;
        }
    }

    private void SetVideo(Video? video, string? selectedKey = null)
    {
        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = null;
        ThumbnailImage = null;

        if (video is null)
        {
            QualityChoices = [];
            QualityKey = "";
            Video = null;
            return;
        }

        QualityChoices = video.Options
            .Select(o => new QualityChoice(o.Key, FormatQualityTitle(o), o))
            .ToList();
        QualityKey = selectedKey ?? video.DefaultKey;
        Video = video;
        LoadThumbnailAsync(video.Thumbnail);
    }

    private void LoadThumbnailAsync(string url)
    {
#if VERIFY
        if (Environment.GetEnvironmentVariable("DOWNLOADER_TEST_INFO_JSON") is not null)
        {
            // Keep verification offline/deterministic unless network is reachable; still try silently.
        }
#endif
        var cts = new CancellationTokenSource();
        _thumbnailCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                using var resp = await Http.GetAsync(url, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return;
                var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested) return;

                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                }
                bmp.Freeze();

                _uiContext.Post(_ =>
                {
                    if (!cts.IsCancellationRequested && Video?.Thumbnail == url)
                    {
                        ThumbnailImage = bmp;
                    }
                }, null);
            }
            catch { }
        });
    }

    private static string FormatQualityTitle(Quality option)
    {
        var details = new List<string> { $"{option.Height}p", option.Ext.ToUpperInvariant() };
        if (option.Fps > 30) details.Add($"{option.Fps} fps");
        if (option.Size is { } size)
        {
            var bytes = DisplayFormatter.Bytes(size.Bytes);
            details.Add(size.IsApproximate ? $"about {bytes}" : bytes);
        }
        else
        {
            details.Add("Size unavailable");
        }
        return string.Join("  ·  ", details);
    }

    private static string ResolveToolsDirectory()
    {
        var packaged = Path.Combine(AppContext.BaseDirectory, "tools");
        if (File.Exists(Path.Combine(packaged, "yt-dlp.exe")))
        {
            return packaged;
        }

        // Dev fallback when running directly from source tree.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tools");
            if (File.Exists(Path.Combine(candidate, "yt-dlp.exe")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        return packaged;
    }

    private ToolProcess MakeTool(IReadOnlyList<string> args)
    {
        var toolsDir = ResolveToolsDirectory();
        var ytDlpPath = Path.Combine(toolsDir, "yt-dlp.exe");
        var denoPath = Path.Combine(toolsDir, "deno.exe");
        var ffmpegDir = File.Exists(Path.Combine(toolsDir, "ffmpeg.exe"))
            ? toolsDir
            : Path.Combine(toolsDir, "lgpl");

        if (_environment is null)
        {
            Directory.CreateDirectory(_sessionDir);
            var roots = Certificates.Prepare(_sessionDir);
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string k && entry.Value is string v)
                {
                    env[k] = v;
                }
            }
            env["SSL_CERT_FILE"] = roots;
            env["REQUESTS_CA_BUNDLE"] = roots;
            env["CURL_CA_BUNDLE"] = roots;
            env["DENO_CERT"] = roots;
            env["PYTHONUTF8"] = "1";
            _environment = env;
        }

        var baseArgs = new List<string>
        {
            "--ignore-config", "--compat-options", "no-certifi", "--no-playlist",
            "--no-colors", "--socket-timeout", "15", "--retries", "2", "--extractor-retries", "1",
            "--no-js-runtimes", "--js-runtimes", "deno:" + denoPath,
            "--ffmpeg-location", ffmpegDir
        };

        var arguments = new List<string>(args);
#if VERIFY
        if (Environment.GetEnvironmentVariable("DOWNLOADER_TEST_INFO_JSON") is { } fixture && arguments.Count >= 2)
        {
            arguments.RemoveRange(arguments.Count - 2, 2);
            arguments.Add("--load-info-json");
            arguments.Add(fixture);
        }
#endif
        baseArgs.AddRange(arguments);
        return new ToolProcess(ytDlpPath, baseArgs, _environment, _sessionDir);
    }

    public static string? Normalize(string input)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(input) > 4096) return null;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri)) return null;

        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("https" or "http")) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null;
        if (!uri.IsDefaultPort) return null;

        // Also reject explicit default ports like :443 or :80 just like URLComponents.port == nil.
        var authorityEnd = input.IndexOf('/', scheme.Length + 3);
        var authority = authorityEnd >= 0 ? input[(scheme.Length + 3)..authorityEnd] : input[(scheme.Length + 3)..];
        if (authority.Contains(':')) return null;

        var host = uri.Host.ToLowerInvariant();
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? id = null;

        if (host == "youtu.be")
        {
            id = parts.Length == 1 ? parts[0] : null;
        }
        else if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com")
        {
            if (parts.Length == 1 && parts[0] == "watch")
            {
                id = GetQueryParam(uri.Query, "v");
            }
            else if (parts.Length == 2 && parts[0] is "shorts" or "live" or "embed" or "v")
            {
                id = parts[1];
            }
        }

        if (id is null || !ResumeStore.VideoIdRegex().IsMatch(id)) return null;
        return "https://www.youtube.com/watch?v=" + id;
    }

    private static string? GetQueryParam(string query, string name)
    {
        if (string.IsNullOrEmpty(query)) return null;
        var span = query.AsSpan();
        if (span[0] == '?') span = span[1..];
        foreach (var pair in span.ToString().Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            var key = Uri.UnescapeDataString(idx >= 0 ? pair[..idx] : pair);
            if (key == name)
            {
                return idx >= 0 ? Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' ')) : "";
            }
        }
        return null;
    }

    private void ClearLookup()
    {
        _pendingLookupCts?.Cancel();
        _pendingLookupCts?.Dispose();
        _pendingLookupCts = null;
        _lookup?.Stop();
        _lookup = null;
        _videoUrl = null;
        IsLookingUp = false;
        SetVideo(null);
    }

    private void Inspect(string input)
    {
        _pendingLookupCts = null;
        if (EditingLocked) return;

        if (Normalize(input) is not { } url)
        {
            LinkError = "Paste a link to a single YouTube video or Short.";
            return;
        }

        IsLookingUp = true;
        try
        {
            var job = MakeTool(["--skip-download", "--dump-single-json", "--", url]);
            _lookup = job;
            job.Start(null, null, result =>
            {
                if (!ReferenceEquals(_lookup, job)) return;
                _lookup = null;
                try
                {
                    if (result.Status != 0)
                        throw new DownloadFailure(MessageForError(result.Error));

                    var metadata = JsonSerializer.Deserialize<Metadata>(result.Output)
                        ?? throw new DownloadFailure("The video information couldn’t be read. Press Enter to retry.");

                    if (url != "https://www.youtube.com/watch?v=" + metadata.Id)
                        throw new DownloadFailure("YouTube returned a different video for this link.");

                    var video = Video.FromMetadata(metadata);
                    _videoUrl = url;
                    SetVideo(video);
                }
                catch (DownloadFailure ex)
                {
                    LinkError = ex.Message;
                }
                catch
                {
                    LinkError = "The video information couldn’t be read. Press Enter to retry.";
                }

                IsLookingUp = false;
                if (_restartQualityKey is { } preferred)
                {
                    _restartQualityKey = null;
                    if (Video is not null)
                    {
                        if (Video.Options.Any(o => o.Key == preferred))
                        {
                            QualityKey = preferred;
                            Download();
                        }
                        else
                        {
                            LinkError = "The original quality is unavailable. Choose another quality to start over.";
                        }
                    }
                }
            }, _uiContext);
        }
        catch (Exception ex)
        {
            _lookup = null;
            IsLookingUp = false;
            _restartQualityKey = null;
            LinkError = "The download engine couldn’t start. " + ex.Message;
        }
    }

    private void Start(SavedTransfer record, bool resuming)
    {
        if (_store is null || record.Quality is not { } quality) return;
        var job = new TransferJob(record, quality, resuming);
        _transfer = job;
        Interrupted = null;
        IsTransferring = true;
        double saved = resuming ? record.SavedBytes() : 0;
        Status = new TransferDisplay(resuming ? TransferPhase.Resuming : TransferPhase.Connecting, saved > 0 ? saved : null);
        _savedFile = null;

        try
        {
            if (resuming && record.Save is { } checkpoint)
            {
                var candidates = new[] { checkpoint.Source(job.Stage), checkpoint.Target(job.Folder) };
                if (candidates.Any(c => c is not null && FileIdentity.FromPath(c) == checkpoint.Identity))
                {
                    Finish(job, new ToolResult(0, [], ""));
                    return;
                }
            }

            _store.Write(record);
            if (!Directory.Exists(job.Stage))
            {
                Directory.CreateDirectory(job.Stage);
            }
            record.ValidateStage();

            var format = string.Join("+", quality.Tracks.Select(t => t.FormatId));
            var escapedStage = job.Stage.Replace("%", "%%");
            var outputTemplate = Path.Combine(escapedStage, "source.%(ext)s");
            var args = new List<string>
            {
                "--no-simulate", "--no-quiet", "--newline", "--progress", "--progress-delta", "0.2",
                "--continue", "--part", "--abort-on-unavailable-fragments",
                "--progress-template", "download:DL%(info.format_id)s|%(progress)j",
                "--progress-template", "postprocess:PP%(progress.status)s",
                "--print", "after_move:FILE%(filepath)j",
                "--format", format, "--merge-output-format", quality.Ext,
                "--paths", job.Stage, "--output", outputTemplate, "--", record.Url
            };

            var engine = MakeTool(args);
            job.Process = engine;
            engine.Start(
                line: line =>
                {
                    if (!ReferenceEquals(_transfer, job) || job.Cancelled || job.ResumeRejected) return;
                    TransferLine(line, job);
                },
                errorLine: line =>
                {
                    if (!ReferenceEquals(_transfer, job) || job.Cancelled || job.ResumeRejected) return;
                    if (!line.Contains("[download] Unable to resume", StringComparison.Ordinal)) return;
                    TransferLine(line, job);
                },
                finished: result =>
                {
                    if (!ReferenceEquals(_transfer, job)) return;
                    Finish(job, result);
                },
                uiContext: _uiContext);
        }
        catch (Exception ex)
        {
            bool writable = IsDirectoryWritable(job.Folder);
            string msg = writable
                ? ex.Message
                : "The selected folder is unavailable. Choose a different folder and try again.";
            Finish(job, new ToolResult(1, [], "ERROR: " + msg));
        }
    }

    private static bool IsDirectoryWritable(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return false;
            var probe = Path.Combine(path, $".write-probe-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void TransferLine(string line, TransferJob job)
    {
        if (job.Resuming && line.Trim() == "[download] Unable to resume")
        {
            job.ResumeRejected = true;
            job.Process?.Stop();
            return;
        }

        if (line.StartsWith("DL", StringComparison.Ordinal))
        {
            int delimiter = line.IndexOf('|');
            if (delimiter > 2)
            {
                var format = line[2..delimiter];
                var json = line[(delimiter + 1)..];
                try
                {
                    var update = JsonSerializer.Deserialize<ProgressUpdate>(json);
                    if (update is not null && job.Update(update, format) is { } progress)
                    {
                        if (Status?.Phase == TransferPhase.Saving) return;
                        Status?.Receive(progress);
#if VERIFY
                        if (progress.Bytes > 0 && (progress.Fraction ?? 0) < 0.95 && progress.Speed.HasValue)
                        {
                            VerificationProgress = true;
                        }
#endif
                    }
                }
                catch { }
            }
        }
        else if (line == "PPstarted" && Status?.Phase == TransferPhase.Downloading)
        {
            Status.Phase = TransferPhase.Saving;
        }
        else if (line.StartsWith("FILE", StringComparison.Ordinal))
        {
            try
            {
                job.FinalPath = JsonSerializer.Deserialize<string>(line[4..]);
            }
            catch { }
        }
    }

    private void Finish(TransferJob job, ToolResult result)
    {
        if (_store is null) return;
        try
        {
            if (job.Cancelled)
            {
                try
                {
                    _store.Clear(job.Record);
                    Status = new TransferDisplay(TransferPhase.Cancelled);
                }
                catch (Exception ex)
                {
                    ShowInterrupted(job.Record, "Couldn’t remove the saved download. " + ex.Message);
                }
                return;
            }

            if (job.ResumeRejected || result.Status != 0)
            {
                bool unavailable = result.Error.Contains("requested format is not available", StringComparison.OrdinalIgnoreCase);
                job.Record = job.Record with { RestartRequired = job.ResumeRejected || unavailable };
                string reason;
                if (job.ResumeRejected) reason = "This stream can’t continue from the saved data.";
                else if (_quitting) reason = "Your progress was saved when the app closed.";
                else reason = MessageForError(result.Error);

                if (_quitting || job.Resuming || job.Record.SavedBytes() > 0)
                {
                    KeepInterrupted(job, reason);
                }
                else
                {
                    try
                    {
                        _store.Clear(job.Record);
                        Status = new TransferDisplay(TransferPhase.Failed, detail: reason);
                    }
                    catch
                    {
                        ShowInterrupted(job.Record, reason);
                    }
                }
                return;
            }

            try
            {
                var output = job.Save(_store);
                _store.Clear(job.Record);
                ShowCompleted(output, job.Folder);
            }
            catch (Exception ex)
            {
                KeepInterrupted(job, ex.Message);
            }
        }
        finally
        {
            _transfer = null;
            IsTransferring = false;
            if (_quitting)
            {
                _uiContext.Post(_ => RequestShutdown?.Invoke(), null);
            }
        }
    }

    private void KeepInterrupted(TransferJob job, string reason)
    {
        job.Record = job.Record with { Interruption = reason };
        try
        {
            _store?.Write(job.Record);
            ShowInterrupted(job.Record);
        }
        catch
        {
            ShowInterrupted(job.Record, reason + " The recovery record couldn’t be updated.");
        }
    }

    private void ShowInterrupted(SavedTransfer record, string? reason = null)
    {
        Interrupted = record;
        double bytes = record.SavedBytes();
        Status = new TransferDisplay(
            TransferPhase.Interrupted,
            bytes: bytes > 0 ? bytes : null,
            detail: reason ?? record.Interruption);
    }

    private void ShowCompleted(string output, string folder)
    {
        _savedFile = output;
        double? size = null;
        try
        {
            if (File.Exists(output))
            {
                size = new FileInfo(output).Length;
            }
        }
        catch { }

        var folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(folderName)) folderName = folder;
        Status = new TransferDisplay(
            TransferPhase.Complete,
            bytes: size,
            fraction: 1.0,
            detail: "Saved to " + folderName);

#if VERIFY
        if (Environment.GetEnvironmentVariable("DOWNLOADER_TEST_DIRECTORY") is not null)
        {
            VerificationNotification = CompletionNotifications.BuildPayload(output);
            return;
        }
#endif
        _notifications.Post(output);
    }

    private static string MessageForError(string error)
    {
        var lines = error.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var explanation = lines
            .LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal))
            ?[6..].Trim() ?? "The download engine returned an error. Try again.";

        if (explanation.Contains("certificate verify failed", StringComparison.OrdinalIgnoreCase))
            return "The network’s certificate couldn’t be verified. Check your system’s network settings and try again.";
        if (explanation.Contains("requested format is not available", StringComparison.OrdinalIgnoreCase))
            return "That quality is unavailable. Pick another quality, or paste the link again to refresh the list.";
        if (explanation.Contains("HTTP Error 403", StringComparison.OrdinalIgnoreCase))
            return "The video server refused the download (HTTP 403). Check that you can access the video.";

        string[] transient = ["timed out", "connection reset", "network is unreachable", "incomplete read", "HTTP Error 503"];
        if (transient.Any(t => explanation.Contains(t, StringComparison.OrdinalIgnoreCase)))
            return "The connection ended before the download could finish.";

        return explanation.Length > 240 ? explanation[..240] : explanation;
    }

    private void NotifyLockAndButtons()
    {
        OnPropertyChanged(nameof(EditingLocked));
        OnPropertyChanged(nameof(EditingEnabled));
        OnPropertyChanged(nameof(ShowInterruptedActions));
        OnPropertyChanged(nameof(ShowStartOverButton));
        OnPropertyChanged(nameof(ShowResumeButton));
        OnPropertyChanged(nameof(ShowIdleActions));
        OnPropertyChanged(nameof(ShowRevealButton));
        OnPropertyChanged(nameof(IsCancelEnabled));
    }

    private static string GetDownloadsFolder()
    {
        if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var pathPtr) == 0)
        {
            try
            {
                var known = Marshal.PtrToStringUni(pathPtr);
                if (!string.IsNullOrEmpty(known)) return known;
            }
            finally
            {
                Marshal.FreeCoTaskMem(pathPtr);
            }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static AppSettings LoadSettings(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(path)) ?? new AppSettings();
            }
        }
        catch { }
        return new AppSettings();
    }

    private void PersistSettings()
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsFile)!;
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, $"settings-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(_settings));
            File.Move(tmp, _settingsFile, overwrite: true);
        }
        catch { }
    }

    public void Dispose() => CleanupOnClosed();

#if VERIFY
    public bool VerificationProgress { get; private set; }
    public NotificationPayload? VerificationNotification { get; private set; }
    public string? SavedFileForVerification => _savedFile;
    public void ForceDestinationForVerification(string folder) => Destination = folder;
#endif

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record WindowBounds(double Left, double Top, double Width, double Height);

public sealed record AppSettings
{
    public string? Destination { get; init; }
    public WindowBounds? WindowBounds { get; init; }
}

public static class DisplayFormatter
{
    public static string Bytes(double bytes)
    {
        long value = (long)Math.Round(bytes);
        if (value <= 0) return "Zero KB";
        if (value < 1000) return value == 1 ? "1 byte" : $"{value} bytes";
        if (value < 1_000_000) return $"{Math.Round(value / 1000.0):0} KB";
        if (value < 1_000_000_000) return $"{value / 1_000_000.0:0.#} MB";
        return $"{value / 1_000_000_000.0:0.##} GB";
    }

    public static string Duration(double duration)
    {
        int seconds = Math.Max(0, (int)Math.Round(duration));
        if (seconds >= 3600)
        {
            return $"{seconds / 3600}:{seconds / 60 % 60:D2}:{seconds % 60:D2}";
        }
        return $"{seconds / 60}:{seconds % 60:D2}";
    }

    public static string? RemainingTime(double seconds)
    {
        int total = Math.Max(1, (int)Math.Round(seconds));
        if (total >= 3600)
        {
            int hours = total / 3600;
            int mins = (total % 3600) / 60;
            return mins > 0 ? $"{hours}h {mins}m" : $"{hours}h";
        }
        if (total >= 60)
        {
            int mins = total / 60;
            int secs = total % 60;
            return secs > 0 ? $"{mins}m {secs}s" : $"{mins}m";
        }
        return $"{total}s";
    }
}
