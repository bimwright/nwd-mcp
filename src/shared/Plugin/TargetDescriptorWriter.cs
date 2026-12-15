using System;
using System.IO;
using System.Text;
using System.Threading;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Security;
using Newtonsoft.Json;

namespace Bimwright.Nwd.Shared.Plugin;

public static class TargetDescriptorWriter
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private const int LockTimeoutMs = 2000;

    public static string GetPath(string dir, int year, int pid)
        => Path.Combine(dir, $"navis-{year}-{pid}.json");

    public static bool Write(string dir, TargetDescriptor d, bool requireOwnership = false)
    {
        var path = GetPath(dir, d.NavisworksYear, d.ProcessId);
        Directory.CreateDirectory(dir);
        // Stage, flush, and ACL the unique temp file outside the registry mutex so concurrent writers never stall on disk/ACL I/O.
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = Utf8NoBom.GetBytes(JsonConvert.SerializeObject(d, Formatting.Indented));
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            FileAcl.RestrictToCurrentUser(temporary);

            return BoundedLogFile.WithLock(TargetRegistry.LockPath(dir), () =>
            {
                BoundedLogFile.RefuseLink(path);
                if (requireOwnership && !Owns(path, d.AuthToken)) return false;
                var existed = false;
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        existed = File.Exists(path);
                        if (existed) File.Replace(temporary, path, null);
                        else File.Move(temporary, path);
                        break;
                    }
                    catch (IOException) when (attempt < 5) { Thread.Sleep(25 << attempt); }
                    catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(25 << attempt); }
                }
                if (existed) FileAcl.RestrictToCurrentUser(path);
                return true;
            }, LockTimeoutMs);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try { File.Delete(temporary); } catch { }
            }
        }
    }

    public static void Delete(string dir, int year, int pid, string authToken)
    {
        try
        {
            var path = GetPath(dir, year, pid);
            BoundedLogFile.WithLock(TargetRegistry.LockPath(dir), () =>
            {
                BoundedLogFile.RefuseLink(path);
                if (Owns(path, authToken)) File.Delete(path);
                return true;
            }, LockTimeoutMs);
        }
        catch {}
    }

    private static bool Owns(string path, string token)
    {
        if (!File.Exists(path) || string.IsNullOrEmpty(token)) return false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 64 * 1024) return false;
            using var reader = new StreamReader(stream);
            return TokenComparison.FixedTimeEquals(
                JsonConvert.DeserializeObject<TargetDescriptor>(reader.ReadToEnd())?.AuthToken,
                token);
        }
        catch { return false; }
    }
}
