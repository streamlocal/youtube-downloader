using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace YouTubeDownloader;

public sealed record FileFormat
{
    [JsonPropertyName("format_id")]
    public string FormatId { get; init; } = "";

    [JsonPropertyName("width")]
    public int? Width { get; init; }

    [JsonPropertyName("height")]
    public int? Height { get; init; }

    [JsonPropertyName("fps")]
    public double? Fps { get; init; }

    [JsonPropertyName("ext")]
    public string? Ext { get; init; }

    [JsonPropertyName("vcodec")]
    public string? Vcodec { get; init; }

    [JsonPropertyName("acodec")]
    public string? Acodec { get; init; }

    [JsonPropertyName("protocol")]
    public string? ProtocolName { get; init; }

    [JsonPropertyName("filesize")]
    public long? Filesize { get; init; }

    [JsonPropertyName("filesize_approx")]
    public long? FilesizeApprox { get; init; }

    [JsonPropertyName("duration")]
    public double? Duration { get; init; }

    [JsonPropertyName("abr")]
    public double? Abr { get; init; }

    [JsonPropertyName("vbr")]
    public double? Vbr { get; init; }

    [JsonPropertyName("tbr")]
    public double? Tbr { get; init; }

    [JsonPropertyName("has_drm")]
    public bool? HasDrm { get; init; }

    [JsonIgnore]
    public int? Resolution => Height is > 0 ? Math.Min(Width ?? Height.Value, Height.Value) : null;

    [JsonIgnore]
    public bool HasVideo => Vcodec is not null && Vcodec != "none";

    [JsonIgnore]
    public bool HasAudio => Acodec is not null && Acodec != "none";

    [JsonIgnore]
    public bool Direct => ProtocolName is "https" or "http";

    [JsonIgnore]
    public bool IsCompatible => Vcodec is not null && (Vcodec.StartsWith("avc1", StringComparison.Ordinal) || Vcodec.StartsWith("h264", StringComparison.Ordinal));

    [JsonIgnore]
    public bool IsAAC => Acodec is not null && (Acodec.StartsWith("mp4a", StringComparison.Ordinal) || Acodec == "aac");

    public FileSizeEstimate? EstimatedSize(double? videoDuration)
    {
        if (Filesize is > 0)
            return new FileSizeEstimate(Filesize.Value, false);
        if (FilesizeApprox is > 0)
            return new FileSizeEstimate(FilesizeApprox.Value, true);

        double? seconds = null;
        if (Duration is > 0 && double.IsFinite(Duration.Value))
            seconds = Duration.Value;
        else if (videoDuration is > 0 && double.IsFinite(videoDuration.Value))
            seconds = videoDuration.Value;

        if (seconds is null)
            return null;

        double bitrate;
        if (Tbr is > 0)
        {
            bitrate = Tbr.Value;
        }
        else
        {
            var audioRate = HasAudio ? Abr : 0.0;
            if (HasAudio && !(audioRate > 0)) return null;
            var videoRate = HasVideo ? Vbr : 0.0;
            if (HasVideo && !(videoRate > 0)) return null;
            bitrate = audioRate!.Value + videoRate!.Value;
        }

        // The extractor reports kilobits per second.
        double raw = Math.Round(bitrate * seconds.Value * 125.0);
        if (!double.IsFinite(raw) || raw <= 0 || raw > long.MaxValue)
            return null;

        long bytes = (long)raw;
        return bytes > 0 ? new FileSizeEstimate(bytes, true) : null;
    }
}

public sealed record FileSizeEstimate(
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("isApproximate")] bool IsApproximate)
{
    public static FileSizeEstimate? Combined(IReadOnlyList<FileFormat> tracks, double? duration)
    {
        long bytes = 0;
        bool isApproximate = tracks.Count > 1;
        foreach (var track in tracks)
        {
            var size = track.EstimatedSize(duration);
            if (size is null) return null;
            try
            {
                bytes = checked(bytes + size.Bytes);
            }
            catch (OverflowException)
            {
                return null;
            }
            isApproximate = isApproximate || size.IsApproximate;
        }
        return bytes > 0 ? new FileSizeEstimate(bytes, isApproximate) : null;
    }
}

public sealed record Quality(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("fps")] int Fps,
    [property: JsonPropertyName("ext")] string Ext,
    [property: JsonPropertyName("size")] FileSizeEstimate? Size,
    [property: JsonPropertyName("tracks")] IReadOnlyList<FileFormat> Tracks);

public sealed record Metadata
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("title")]
    public string Title { get; init; } = "";

    [JsonPropertyName("uploader")]
    public string? Uploader { get; init; }

    [JsonPropertyName("channel")]
    public string? Channel { get; init; }

    [JsonPropertyName("duration")]
    public double? Duration { get; init; }

    [JsonPropertyName("is_live")]
    public bool? IsLive { get; init; }

    [JsonPropertyName("live_status")]
    public string? LiveStatus { get; init; }

    [JsonPropertyName("formats")]
    public IReadOnlyList<FileFormat> Formats { get; init; } = [];
}

public sealed partial record Video
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("title")]
    public string Title { get; init; } = "";

    [JsonPropertyName("author")]
    public string Author { get; init; } = "";

    [JsonPropertyName("duration")]
    public double? Duration { get; init; }

    [JsonPropertyName("thumbnail")]
    public string Thumbnail { get; init; } = "";

    [JsonPropertyName("options")]
    public IReadOnlyList<Quality> Options { get; init; } = [];

    [JsonPropertyName("defaultKey")]
    public string DefaultKey { get; init; } = "";

    public Video() { }

    public static Video FromMetadata(Metadata metadata)
    {
        if (metadata.IsLive == true || metadata.LiveStatus == "is_upcoming")
        {
            throw new DownloadFailure("Choose a recorded video. Live streams can be downloaded after the recording is available.");
        }

        var formats = metadata.Formats
            .Where(f => f.HasDrm != true && FormatIdRegex().IsMatch(f.FormatId))
            .ToList();

        var audio = formats
            .Where(f => !f.HasVideo && f.HasAudio && !f.FormatId.EndsWith("-drc", StringComparison.Ordinal))
            .ToList();

        FileFormat? BestAudio(Func<FileFormat, bool> matches)
        {
            return audio
                .Where(matches)
                .OrderByDescending(f => f.Direct)
                .ThenByDescending(f => f.Abr ?? f.Tbr ?? 0.0)
                .FirstOrDefault();
        }

        var aac = BestAudio(f => f.Ext == "m4a" && f.IsAAC);
        var opus = BestAudio(f => f.Ext == "webm" && f.Acodec == "opus");
        var fallback = BestAudio(_ => true);

        var candidates = new List<Candidate>();
        foreach (var video in formats)
        {
            if (!video.HasVideo || video.Resolution is not > 0) continue;
            if (video.Ext is not ("mp4" or "webm" or "mkv")) continue;

            if (video.HasAudio)
            {
                candidates.Add(new Candidate(video, null, video.Ext));
            }
            else if (video.Ext == "mp4" && video.IsCompatible && aac is not null)
            {
                candidates.Add(new Candidate(video, aac, "mp4"));
            }
            else if (video.Ext == "webm" && opus is not null)
            {
                candidates.Add(new Candidate(video, opus, "webm"));
            }
            else if (video.Ext == "mp4" && aac is not null)
            {
                candidates.Add(new Candidate(video, aac, "mp4"));
            }
            else if (fallback is not null)
            {
                candidates.Add(new Candidate(video, fallback, "mkv"));
            }
        }

        var selectedOptions = candidates
            .GroupBy(c => c.Video.Resolution ?? 0)
            .OrderByDescending(g => g.Key)
            .Select(g =>
            {
                int height = g.Key;
                var best = g
                    .OrderByDescending(c => c.DirectlyDownloadable)
                    .ThenByDescending(c => c.Fps)
                    .ThenByDescending(c => c.Compatible)
                    .ThenByDescending(c => c.Video.Tbr ?? 0.0)
                    .First();
                var tracks = best.Audio is null
                    ? new List<FileFormat> { best.Video }
                    : new List<FileFormat> { best.Video, best.Audio };
                return new Quality(
                    height.ToString(),
                    height,
                    best.Fps,
                    best.Ext,
                    FileSizeEstimate.Combined(tracks, metadata.Duration),
                    tracks);
            })
            .ToList();

        var defaultQuality = selectedOptions.FirstOrDefault(o => o.Height <= 1080) ?? selectedOptions.LastOrDefault();
        if (defaultQuality is null)
        {
            throw new DownloadFailure("YouTube returned no downloadable video qualities for this link.");
        }

        return new Video
        {
            Id = metadata.Id,
            Title = metadata.Title,
            Author = metadata.Uploader ?? metadata.Channel ?? "YouTube",
            Duration = metadata.Duration,
            Thumbnail = $"https://i.ytimg.com/vi/{metadata.Id}/hqdefault.jpg",
            Options = selectedOptions,
            DefaultKey = defaultQuality.Key
        };
    }

    private sealed record Candidate(FileFormat Video, FileFormat? Audio, string Ext)
    {
        public int Fps => (int)Math.Round(Video.Fps ?? 0.0);
        public bool DirectlyDownloadable => Video.Direct && (Audio?.Direct ?? true);
        public bool Compatible => Ext == "mp4" && Video.IsCompatible;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    public static partial Regex FormatIdRegex();
}

public sealed class DownloadFailure(string message) : Exception(message);

public sealed record ToolResult(int Status, byte[] Output, string Error);

public sealed class ToolProcess : IDisposable
{
    private readonly Process _process;
    private readonly JobObject? _job;
    private int _disposed;

    public ToolProcess(string executable, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment, string cwd)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in environment)
        {
            startInfo.Environment[key] = value;
        }

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _job = JobObject.TryCreateKillOnClose();
    }

    public void Start(
        Action<string>? line,
        Action<string>? errorLine,
        Action<ToolResult> finished,
        SynchronizationContext? uiContext = null)
    {
        uiContext ??= SynchronizationContext.Current;
        void Post(Action action)
        {
            if (uiContext is not null) uiContext.Post(_ => action(), null);
            else action();
        }

        _process.Start();
        _job?.AssignProcess(_process);
        try { _process.StandardInput.Close(); } catch { }

        var outputStream = new MemoryStream();
        var errorStream = new MemoryStream();

        async Task ReadStreamAsync(Stream stream, MemoryStream destination, bool capture, Action<string>? onLine)
        {
            var chunk = new byte[32_768];
            var pending = new List<byte>();
            while (true)
            {
                int count = await stream.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                if (count <= 0) break;

                if (capture)
                {
                    destination.Write(chunk, 0, count);
                }

                if (onLine is not null)
                {
                    for (int i = 0; i < count; i++)
                    {
                        byte b = chunk[i];
                        if (b == 10) // '\n'
                        {
                            int len = pending.Count;
                            if (len > 0 && pending[len - 1] == 13) len--; // trim '\r'
                            var text = Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(pending)[..len]);
                            pending.Clear();
                            Post(() => onLine(text));
                        }
                        else
                        {
                            pending.Add(b);
                        }
                    }
                }
            }

            if (onLine is not null && pending.Count > 0)
            {
                int len = pending.Count;
                if (len > 0 && pending[len - 1] == 13) len--;
                var text = Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(pending)[..len]);
                Post(() => onLine(text));
            }
        }

        var outTask = ReadStreamAsync(_process.StandardOutput.BaseStream, outputStream, line is null, line);
        var errTask = ReadStreamAsync(_process.StandardError.BaseStream, errorStream, true, errorLine);

        _ = Task.Run(async () =>
        {
            await _process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
            var result = new ToolResult(
                _process.ExitCode,
                outputStream.ToArray(),
                Encoding.UTF8.GetString(errorStream.ToArray()));
            Dispose();
            Post(() => finished(result));
        });
    }

    public void Stop()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process already exited.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _process.Dispose();
        _job?.Dispose();
    }

    private sealed class JobObject : IDisposable
    {
        private readonly SafeWaitHandle _handle;

        private JobObject(SafeWaitHandle handle) => _handle = handle;

        public static JobObject? TryCreateKillOnClose()
        {
            var handle = CreateJobObjectW(IntPtr.Zero, null);
            if (handle.IsInvalid) return null;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = 0x2000 // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };
            int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(handle, 9, ptr, (uint)size))
                {
                    handle.Dispose();
                    return null;
                }
                return new JobObject(handle);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public void AssignProcess(Process process)
        {
            try { AssignProcessToJobObject(_handle, process.Handle); } catch { }
        }

        public void Dispose() => _handle.Dispose();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeWaitHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeWaitHandle hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(SafeWaitHandle hJob, IntPtr hProcess);

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }
    }
}

public static class Certificates
{
    public static string Prepare(string directory)
    {
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var now = DateTime.UtcNow;

        void ExportStore(StoreName name, StoreLocation location)
        {
            using var store = new X509Store(name, location);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            foreach (var cert in store.Certificates)
            {
                if (cert.NotBefore.ToUniversalTime() > now || cert.NotAfter.ToUniversalTime() <= now)
                    continue;

                if (!seen.Add(cert.Thumbprint))
                    continue;

                var b64 = Convert.ToBase64String(cert.RawData, Base64FormattingOptions.InsertLineBreaks);
                sb.AppendLine("-----BEGIN CERTIFICATE-----");
                sb.AppendLine(b64);
                sb.AppendLine("-----END CERTIFICATE-----");
            }
        }

        ExportStore(StoreName.Root, StoreLocation.LocalMachine);
        ExportStore(StoreName.Root, StoreLocation.CurrentUser);
        try { ExportStore(StoreName.AuthRoot, StoreLocation.LocalMachine); } catch { }

        var file = Path.Combine(directory, "trusted-roots.pem");
        var temp = Path.Combine(directory, $"trusted-roots-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, file, overwrite: true);
        return file;
    }
}

public sealed record ProgressUpdate
{
    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("filename")]
    public string? Filename { get; init; }

    [JsonPropertyName("downloaded_bytes")]
    public double? DownloadedBytes { get; init; }

    [JsonPropertyName("total_bytes")]
    public double? TotalBytes { get; init; }

    [JsonPropertyName("total_bytes_estimate")]
    public double? TotalBytesEstimate { get; init; }

    [JsonPropertyName("speed")]
    public double? Speed { get; init; }

    [JsonPropertyName("eta")]
    public double? Eta { get; init; }
}

public struct TransferProgress
{
    public double Bytes;
    public double? Total;
    public double? Fraction;
    public double? Speed;
    public double? Eta;
    public string? Track;
}

public sealed class TransferJob
{
    public SavedTransfer Record { get; set; }
    public Quality Quality { get; }
    public bool Resuming { get; }
    public bool Cancelled { get; set; }
    public bool ResumeRejected { get; set; }
    public string? FinalPath { get; set; }
    public ToolProcess? Process { get; set; }

    private readonly Dictionary<string, double> _previous = new();

    public string Folder => Record.Folder;
    public string Stage => Record.Stage;

    public TransferJob(SavedTransfer record, Quality quality, bool resuming)
    {
        Record = record;
        Quality = quality;
        Resuming = resuming;
        if (resuming)
        {
            try
            {
                var files = record.MediaFiles();
                for (int i = 0; i < quality.Tracks.Count; i++)
                {
                    var track = quality.Tracks[i];
                    var stem = quality.Tracks.Count == 1 ? "source." : $"source.f{track.FormatId}.";
                    var amount = files
                        .Where(f => Path.GetFileName(f.Path).StartsWith(stem, StringComparison.Ordinal))
                        .Select(f => f.Bytes)
                        .DefaultIfEmpty(0L)
                        .Max();
                    _previous[i.ToString()] = amount;
                }
            }
            catch
            {
                // Ignore if stage folder cannot be read yet; start() will validate.
            }
        }
    }

    public TransferProgress? Update(ProgressUpdate update, string formatId)
    {
        var rawBytes = update.DownloadedBytes ?? (update.Status == "finished" ? update.TotalBytes : null);
        if (rawBytes is not double bytes) return null;

        int trackIndex = -1;
        for (int i = 0; i < Quality.Tracks.Count; i++)
        {
            if (Quality.Tracks[i].FormatId == formatId)
            {
                trackIndex = i;
                break;
            }
        }

        string key = trackIndex >= 0 ? trackIndex.ToString() : (update.Filename ?? formatId);
        _previous[key] = _previous.TryGetValue(key, out var existing) ? Math.Max(bytes, existing) : bytes;

        double received = _previous.Values.Sum();
        double? currentTotal = update.TotalBytes ?? update.TotalBytesEstimate;
        double? predictedTotal = Quality.Size is { } s ? s.Bytes : null;
        double? expected = Quality.Tracks.Count == 1 ? (currentTotal ?? predictedTotal) : predictedTotal;

        var progress = new TransferProgress { Bytes = received };
        if (expected is > 0)
        {
            progress.Total = Math.Max(received, expected.Value);
            progress.Fraction = received / expected.Value;
        }
        else if (trackIndex >= 0 && currentTotal is > 0)
        {
            progress.Fraction = (trackIndex + Math.Min(1.0, bytes / currentTotal.Value)) / Quality.Tracks.Count;
        }

        if (update.Speed is > 0 && update.Status != "finished")
        {
            progress.Speed = update.Speed.Value;
            if (expected is not null && expected.Value > received)
            {
                progress.Eta = (expected.Value - received) / update.Speed.Value;
            }
            else if (Quality.Tracks.Count == 1)
            {
                progress.Eta = update.Eta;
            }
        }

        if (Quality.Tracks.Count > 1 && trackIndex >= 0)
        {
            progress.Track = trackIndex == 0 ? "Downloading video" : "Downloading audio";
        }

        return progress;
    }

    public string Save(ResumeStore store)
    {
        string? source = null;
        if (Record.Save is { } checkpoint)
        {
            var targetCandidate = checkpoint.Target(Folder);
            if (targetCandidate is not null && FileIdentity.FromPath(targetCandidate) == checkpoint.Identity)
            {
                return targetCandidate;
            }
            var pending = checkpoint.Source(Stage);
            if (pending is not null && FileIdentity.FromPath(pending) == checkpoint.Identity)
            {
                source = pending;
            }
        }

        if (FinalPath is not null)
        {
            source = Path.GetFullPath(FinalPath);
        }

        Record.ValidateStage();
        var stageFull = Path.GetFullPath(Stage).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (source is null ||
            !string.Equals(Path.GetDirectoryName(source)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), stageFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new DownloadFailure("The download finished without a usable video file.");
        }

        var ext = Path.GetExtension(source).TrimStart('.').ToLowerInvariant();
        if (ext is not ("mp4" or "webm" or "mkv"))
        {
            throw new DownloadFailure("The download finished without a usable video file.");
        }

        var identity = FileIdentity.FromPath(source) ?? throw new DownloadFailure("The download finished without a usable video file.");
        var video = Record.Video;
        var title = SanitizeTitle(video.Title);
        var basename = $"{title} [{video.Id}]";

        int copy = 1;
        while (true)
        {
            var suffix = copy == 1 ? "" : $" ({copy})";
            var target = Path.Combine(Folder, $"{basename}{suffix}.{ext}");
            if (File.Exists(target))
            {
                copy++;
                continue;
            }

            var updated = Record with
            {
                Save = new SaveCheckpoint(Path.GetFileName(source), Path.GetFileName(target), identity)
            };
            Record = updated;
            store.Write(updated);

            try
            {
                // Move without overwrite so two concurrent writers cannot clobber an existing file.
                File.Move(source, target, overwrite: false);
                return target;
            }
            catch (IOException) when (File.Exists(target))
            {
                copy++;
            }
        }
    }

    private static string SanitizeTitle(string rawTitle)
    {
        var sb = new StringBuilder(rawTitle.Length);
        foreach (char ch in rawTitle)
        {
            if (ch is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*' || char.IsControl(ch))
                sb.Append(' ');
            else
                sb.Append(ch);
        }

        var trimmed = sb.ToString().Trim().Trim('.');
        var limited = TruncateUtf8Bytes(trimmed, 170).Trim();
        return string.IsNullOrEmpty(limited) ? "YouTube video" : limited;
    }

    private static string TruncateUtf8Bytes(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
        var bytes = Encoding.UTF8.GetBytes(text);
        int len = maxBytes;
        while (len > 0 && (bytes[len] & 0xC0) == 0x80)
        {
            len--;
        }
        return Encoding.UTF8.GetString(bytes, 0, len);
    }
}
