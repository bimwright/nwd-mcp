using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Bimwright.Nwd.Server;

/// <summary>
/// File helpers for the gateway's own per-user stores (code modules, user skills) under
/// <c>%LOCALAPPDATA%\Bimwright\nwd-mcp\</c>: the family's atomic file swap and the link refusal.
/// </summary>
internal static class LocalStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>
    /// Writes <paramref name="text"/> to a new temporary file beside <paramref name="path"/>, flushes it, then swaps it in
    /// (File.Replace, or File.Move for a new file), retrying a sharing violation up to five times like ReportStore and the
    /// descriptor writer. A reader sees the old file or the new one, never a partial write.
    /// </summary>
    internal static void WriteAtomic(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = Utf8NoBom.GetBytes(text);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    break;
                }
                catch (IOException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
            }
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// True when <paramref name="path"/> or any existing folder above it, up to the drive root, is a symbolic link,
    /// junction or other reparse point, or when its attributes cannot be read (rvt-mcp's UserSkillStore rule).
    /// </summary>
    internal static bool HasLink(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                var trimmed = current.Length > 3 ? current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : current;
                if (!File.Exists(trimmed) && !Directory.Exists(trimmed)) continue;
                if ((File.GetAttributes(trimmed) & FileAttributes.ReparsePoint) != 0) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }
}
