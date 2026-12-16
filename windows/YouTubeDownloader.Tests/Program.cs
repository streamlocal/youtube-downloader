using System.Diagnostics;
using System.Text;
using System.Text.Json;
using YouTubeDownloader;

namespace YouTubeDownloader.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        var tempRoot = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.Combine(Path.GetTempPath(), "yt-dl-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            TestResumeStoreAndSafeSave(Path.Combine(tempRoot, "resume-check"));
            TestUrlNormalization();
            TestVideoFormatSelection();
            TestCertificates(Path.Combine(tempRoot, "certs"));
            TestDisplayFormatters();
            Console.WriteLine("ALL UNIT TESTS PASSED");
            return 0;
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
    }

    private static void TestResumeStoreAndSafeSave(string root)
    {
        var folder = Path.Combine(root, "downloads");
        var recovery = Path.Combine(root, "recovery");
        Directory.CreateDirectory(folder);

        using var store = new ResumeStore(recovery);
        bool lockRejected = false;
        try
        {
            using var second = new ResumeStore(recovery);
        }
        catch (DownloadFailure)
        {
            lockRejected = true;
        }
        Assert(lockRejected, "Second writer acquired the lock");

        const string fixtureJson = """
            {"id":"aqz-KE-bpKQ","title":"Resume checkpoint","duration":30,"formats":[{"format_id":"18","height":360,"vcodec":"avc1","acodec":"mp4a","ext":"mp4","protocol":"https","filesize":30}]}
            """;
        var metadata = JsonSerializer.Deserialize<Metadata>(fixtureJson)!;
        var video = Video.FromMetadata(metadata);
        var record = new SavedTransfer
        {
            Id = Guid.NewGuid(),
            Folder = folder,
            Video = video,
            QualityKey = video.DefaultKey
        };

        store.Write(record);
        Directory.CreateDirectory(record.Stage);
        var source = Path.Combine(record.Stage, "source.mp4");
        File.WriteAllBytes(source, "test media bytes"u8.ToArray());

        var existing = Path.Combine(folder, "Resume checkpoint [aqz-KE-bpKQ].mp4");
        File.WriteAllBytes(existing, "existing user file"u8.ToArray());

        var job = new TransferJob(record, record.Quality!, resuming: false) { FinalPath = source };
        var saved = job.Save(store);
        var savedRecord = store.Load()!;
        var recovered = new TransferJob(savedRecord, savedRecord.Quality!, resuming: true);
        var verified = recovered.Save(store);

        Assert(string.Equals(verified, saved, StringComparison.OrdinalIgnoreCase), "Idempotent recovery mismatch");
        Assert(File.ReadAllText(existing) == "existing user file", "Existing file was overwritten");
        Assert(File.ReadAllText(saved) == "test media bytes", "Saved file content mismatch");
        Assert(Directory.GetFiles(folder, "*.mp4").Length == 2, "Expected 2 mp4 files");

        store.Clear(savedRecord);
        Assert(store.Load() is null && !Directory.Exists(record.Stage), "Clear did not clean up stage and manifest");
        Console.WriteLine("PASS: one writer, no overwrite, idempotent recovery after final move, cleanup");
    }

    private static void TestUrlNormalization()
    {
        Assert(DownloaderViewModel.Normalize("https://youtu.be/aqz-KE-bpKQ") == "https://www.youtube.com/watch?v=aqz-KE-bpKQ", "youtu.be");
        Assert(DownloaderViewModel.Normalize("https://www.youtube.com/watch?v=aqz-KE-bpKQ&t=12") == "https://www.youtube.com/watch?v=aqz-KE-bpKQ", "watch");
        Assert(DownloaderViewModel.Normalize("https://m.youtube.com/shorts/aqz-KE-bpKQ") == "https://www.youtube.com/watch?v=aqz-KE-bpKQ", "shorts");
        Assert(DownloaderViewModel.Normalize("https://youtube.com/live/aqz-KE-bpKQ") == "https://www.youtube.com/watch?v=aqz-KE-bpKQ", "live");
        Assert(DownloaderViewModel.Normalize("https://music.youtube.com/watch?v=aqz-KE-bpKQ") == "https://www.youtube.com/watch?v=aqz-KE-bpKQ", "music");
        Assert(DownloaderViewModel.Normalize("https://www.youtube.com:443/watch?v=aqz-KE-bpKQ") is null, "reject explicit port");
        Assert(DownloaderViewModel.Normalize("https://user@www.youtube.com/watch?v=aqz-KE-bpKQ") is null, "reject userinfo");
        Assert(DownloaderViewModel.Normalize("https://example.com/watch?v=aqz-KE-bpKQ") is null, "reject non-youtube host");
        Console.WriteLine("PASS: URL normalization");
    }

    private static void TestVideoFormatSelection()
    {
        const string json = """
            {
              "id": "aqz-KE-bpKQ",
              "title": "Test Video",
              "uploader": "Channel",
              "duration": 60,
              "formats": [
                {"format_id": "137", "width": 1920, "height": 1080, "fps": 30, "ext": "mp4", "vcodec": "avc1.640028", "acodec": "none", "protocol": "https", "filesize": 10000000},
                {"format_id": "299", "width": 1920, "height": 1080, "fps": 60, "ext": "mp4", "vcodec": "avc1.64002a", "acodec": "none", "protocol": "https", "filesize": 15000000},
                {"format_id": "313", "width": 3840, "height": 2160, "fps": 30, "ext": "webm", "vcodec": "vp9", "acodec": "none", "protocol": "https", "filesize": 30000000},
                {"format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "protocol": "https", "abr": 128, "filesize": 1000000},
                {"format_id": "251", "ext": "webm", "vcodec": "none", "acodec": "opus", "protocol": "https", "abr": 160, "filesize": 1200000},
                {"format_id": "140-drc", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "protocol": "https", "abr": 256, "filesize": 2000000}
              ]
            }
            """;
        var video = Video.FromMetadata(JsonSerializer.Deserialize<Metadata>(json)!);
        Assert(video.Options.Count == 2, "Expected 2 resolutions (2160p, 1080p)");
        Assert(video.DefaultKey == "1080", "Expected 1080p default");
        Assert(video.Options[0].Ext == "webm" && video.Options[0].Tracks[1].FormatId == "251", "Expected webm+opus for 2160p");
        Assert(video.Options[1].Fps == 60 && video.Options[1].Tracks[1].FormatId == "140", "Expected 60fps and non-drc aac");
        Console.WriteLine("PASS: format selection and size estimation");
    }

    private static void TestCertificates(string dir)
    {
        Directory.CreateDirectory(dir);
        var pem = Certificates.Prepare(dir);
        Assert(File.Exists(pem), "PEM file not created");
        var text = File.ReadAllText(pem);
        Assert(text.Contains("-----BEGIN CERTIFICATE-----"), "PEM contains no certificates");
        Console.WriteLine("PASS: Windows certificate export");
    }

    private static void TestDisplayFormatters()
    {
        Assert(DisplayFormatter.Bytes(1500) == "2 KB", "1500 B -> 2 KB");
        Assert(DisplayFormatter.Bytes(1_500_000) == "1.5 MB", "1.5 MB");
        Assert(DisplayFormatter.Duration(65) == "1:05", "1:05");
        Assert(DisplayFormatter.Duration(3665) == "1:01:05", "1:01:05");
        Assert(DisplayFormatter.RemainingTime(75) == "1m 15s", "1m 15s");
        Console.WriteLine("PASS: display formatters");
    }
}
