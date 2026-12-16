using System.Diagnostics;
using System.IO;
using Microsoft.Toolkit.Uwp.Notifications;

namespace YouTubeDownloader;

public sealed record NotificationPayload(string Title, string Body, string FilePath);

public sealed class CompletionNotifications
{
    public void Register()
    {
        try
        {
            ToastNotificationManagerCompat.OnActivated += toastArgs =>
            {
                var args = ToastArguments.Parse(toastArgs.Argument);
                if (args.TryGetValue("filePath", out string filePath) && Path.IsPathFullyQualified(filePath))
                {
                    RevealInExplorer(filePath);
                }
            };
        }
        catch
        {
            // Ignore registration failures in restricted/headless test sessions.
        }
    }

    public static NotificationPayload BuildPayload(string filePath)
    {
        return new NotificationPayload("Download complete", Path.GetFileName(filePath), filePath);
    }

    public void Post(string filePath)
    {
        try
        {
            var payload = BuildPayload(filePath);
            new ToastContentBuilder()
                .AddArgument("action", "reveal")
                .AddArgument("filePath", payload.FilePath)
                .AddText(payload.Title)
                .AddText(payload.Body)
                .Show();
        }
        catch
        {
            // Ignore notification errors (e.g. disabled in Windows settings).
        }
    }

    public static void RevealInExplorer(string filePath, string? fallbackFolder = null)
    {
        if (File.Exists(filePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true
            });
            return;
        }

        var folder = Path.GetDirectoryName(filePath) ?? fallbackFolder;
        if (folder is not null && Directory.Exists(folder))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
    }
}
