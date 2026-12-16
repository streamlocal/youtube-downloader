using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace YouTubeDownloader;

public sealed record SavedTransfer
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("folder")]
    public string Folder { get; init; } = "";

    [JsonPropertyName("video")]
    public Video Video { get; init; } = new();

    [JsonPropertyName("qualityKey")]
    public string QualityKey { get; init; } = "";

    [JsonPropertyName("restartRequired")]
    public bool RestartRequired { get; init; }

    [JsonPropertyName("interruption")]
    public string? Interruption { get; init; }

    [JsonPropertyName("save")]
    public SaveCheckpoint? Save { get; init; }

    [JsonIgnore]
    public string Url => "https://www.youtube.com/watch?v=" + Video.Id;

    [JsonIgnore]
    public string Stage => Path.Combine(Folder, $".youtube-download-{Id:D}");

    [JsonIgnore]
    public Quality? Quality => Video.Options.FirstOrDefault(o => o.Key == QualityKey);

    private static readonly HashSet<string> AllowedExtensions =
        new(["mp4", "m4a", "webm", "mkv", "mp3", "aac", "ogg", "opus", "mka"], StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<(string Path, long Bytes)> MediaFiles()
    {
        ValidateStage();
        var results = new List<(string Path, long Bytes)>();
        foreach (var entry in Directory.EnumerateFiles(Stage))
        {
            var filename = Path.GetFileName(entry);
            if (!filename.StartsWith("source.", StringComparison.Ordinal) ||
                filename.Contains(".temp.", StringComparison.Ordinal) ||
                filename.Contains("-Frag", StringComparison.Ordinal))
            {
                continue;
            }

            var extWithDot = Path.GetExtension(filename);
            var ext = string.Equals(extWithDot, ".part", StringComparison.OrdinalIgnoreCase)
                ? Path.GetExtension(Path.GetFileNameWithoutExtension(filename))
                : extWithDot;
            ext = ext.TrimStart('.');

            if (!AllowedExtensions.Contains(ext))
                continue;

            var info = new FileInfo(entry);
            if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                continue;
            if (info.Length <= 0)
                continue;

            results.Add((entry, info.Length));
        }
        return results;
    }

    public void ValidateStage()
    {
        try
        {
            var info = new DirectoryInfo(Stage);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DownloadFailure("The saved download folder is unavailable.");
            }
        }
        catch (DownloadFailure)
        {
            throw;
        }
        catch
        {
            throw new DownloadFailure("The saved download folder is unavailable.");
        }
    }

    public double SavedBytes()
    {
        try
        {
            return MediaFiles().Sum(f => (double)f.Bytes);
        }
        catch
        {
            return 0;
        }
    }
}

public readonly record struct FileIdentity(
    [property: JsonPropertyName("volume")] uint Volume,
    [property: JsonPropertyName("fileIndex")] ulong FileIndex)
{
    public static FileIdentity? FromPath(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return null;

            using var handle = CreateFileW(
                path,
                0, // metadata query only
                FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero,
                FileMode.Open,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid) return null;
            if (!GetFileInformationByHandle(handle, out var info)) return null;
            if ((info.dwFileAttributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return null;

            ulong index = ((ulong)info.nFileIndexHigh << 32) | info.nFileIndexLow;
            return new FileIdentity(info.dwVolumeSerialNumber, index);
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        FileShare dwShareMode,
        IntPtr lpSecurityAttributes,
        FileMode dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out BY_HANDLE_FILE_INFORMATION lpFileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint dwVolumeSerialNumber;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint nNumberOfLinks;
        public uint nFileIndexHigh;
        public uint nFileIndexLow;
    }
}

public sealed record SaveCheckpoint(
    [property: JsonPropertyName("sourceName")] string SourceName,
    [property: JsonPropertyName("targetName")] string TargetName,
    [property: JsonPropertyName("identity")] FileIdentity Identity)
{
    public string? Source(string directory) => ResolveFile(SourceName, directory);
    public string? Target(string directory) => ResolveFile(TargetName, directory);

    private static string? ResolveFile(string name, string directory)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.Contains('/') || name.Contains('\\'))
            return null;
        return Path.Combine(directory, name);
    }
}

public sealed partial class ResumeStore : IDisposable
{
    private readonly string _directory;
    private readonly string _manifest;
    private readonly FileStream _lockStream;

    public ResumeStore(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        _manifest = Path.Combine(directory, "interrupted-download.json");
        var lockFile = Path.Combine(directory, "download.lock");

        try
        {
            _lockStream = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new DownloadFailure("Another Downloader process is still running. Reopen this window when it finishes.");
        }
        catch
        {
            throw new DownloadFailure("Couldn’t open the download recovery folder.");
        }
    }

    public SavedTransfer? Load()
    {
        if (!File.Exists(_manifest)) return null;

        var data = File.ReadAllBytes(_manifest);
        var record = JsonSerializer.Deserialize<SavedTransfer>(data);
        if (record is null ||
            !Path.IsPathFullyQualified(record.Folder) ||
            !VideoIdRegex().IsMatch(record.Video.Id) ||
            record.Quality is not { } quality ||
            quality.Ext is not ("mp4" or "webm" or "mkv") ||
            quality.Tracks.Count == 0 ||
            !quality.Tracks.All(t => Video.FormatIdRegex().IsMatch(t.FormatId)))
        {
            throw new DownloadFailure("The saved download record couldn’t be read.");
        }

        return record;
    }

    public void Write(SavedTransfer record)
    {
        var temp = Path.Combine(_directory, $"interrupted-download-{Guid.NewGuid():N}.tmp");
        var json = JsonSerializer.SerializeToUtf8Bytes(record);
        File.WriteAllBytes(temp, json);
        File.Move(temp, _manifest, overwrite: true);
    }

    public void Clear(SavedTransfer record)
    {
        if (Directory.Exists(record.Stage))
        {
            Directory.Delete(record.Stage, recursive: true);
        }
        if (File.Exists(_manifest))
        {
            File.Delete(_manifest);
        }
    }

    public void Dispose()
    {
        _lockStream.Dispose();
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    public static partial Regex VideoIdRegex();
}
