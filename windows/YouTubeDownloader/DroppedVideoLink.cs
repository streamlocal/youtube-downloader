using System.IO;
using System.Text;
using System.Windows;

namespace YouTubeDownloader;

public static class DroppedVideoLink
{
    public static bool CanAccept(IDataObject data)
    {
        return data.GetDataPresent("UniformResourceLocatorW") ||
               data.GetDataPresent("UniformResourceLocator") ||
               data.GetDataPresent(DataFormats.UnicodeText) ||
               data.GetDataPresent(DataFormats.Text) ||
               HasShortcutFile(data);
    }

    public static string? Extract(IDataObject data)
    {
        if (ReadUrlStream(data, "UniformResourceLocatorW", Encoding.Unicode) is { } wideUrl)
            return wideUrl;

        if (ReadUrlStream(data, "UniformResourceLocator", Encoding.ASCII) is { } ansiUrl)
            return ansiUrl;

        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string uText)
            return uText;

        if (data.GetDataPresent(DataFormats.Text) && data.GetData(DataFormats.Text) is string aText)
            return aText;

        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files)
            {
                if (string.Equals(Path.GetExtension(file), ".url", StringComparison.OrdinalIgnoreCase) && File.Exists(file))
                {
                    foreach (var line in File.ReadLines(file))
                    {
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                        {
                            return line[4..].Trim();
                        }
                    }
                }
            }
        }

        return null;
    }

    private static bool HasShortcutFile(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop)) return false;
        if (data.GetData(DataFormats.FileDrop) is not string[] files) return false;
        return files.Any(f => string.Equals(Path.GetExtension(f), ".url", StringComparison.OrdinalIgnoreCase));
    }

    private static string? ReadUrlStream(IDataObject data, string format, Encoding encoding)
    {
        if (!data.GetDataPresent(format)) return null;
        if (data.GetData(format) is MemoryStream ms)
        {
            var raw = encoding.GetString(ms.ToArray());
            int nul = raw.IndexOf('\0');
            return (nul >= 0 ? raw[..nul] : raw).Trim();
        }
        return data.GetData(format) as string;
    }
}
