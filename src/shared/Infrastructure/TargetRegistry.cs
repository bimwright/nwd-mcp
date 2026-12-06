using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Security;

namespace Bimwright.Nwd.Shared.Infrastructure;

/// <summary>
/// Reads per-instance descriptors (BW-TARGET-001 §5.3, §5.6, liveness L1). A descriptor is live when
/// its process exists and, if the descriptor records <c>process_start_utc</c>, the observed start time
/// is within one second of it. Heartbeat age is never used. Only descriptors proven dead are deleted.
/// </summary>
public sealed class TargetRegistry
{
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(1);
    private const int LockTimeoutMs = 2000;
    private readonly string _dir;
    private readonly Func<int, ProcessProbe> _probe;

    public TargetRegistry(string directory) : this(directory, null) { }

    /// <param name="probe">Test seam: reads a process by PID. Default uses the OS.</param>
    public TargetRegistry(string directory, Func<int, ProcessProbe>? probe)
    { _dir = directory; _probe = probe ?? ProcessProbe.Read; }

    /// <summary>
    /// Reads descriptor JSON snapshots under the registry mutex (serializing against File.Replace visibility gaps
    /// on Windows NTFS), then releases the mutex before probing OS processes. Only proven-dead descriptors
    /// re-acquire the mutex to delete.
    /// </summary>
    public IReadOnlyList<TargetDescriptor> List()
    {
        List<(string File, TargetDescriptor Descriptor)> candidates;
        try { candidates = BoundedLogFile.WithLock(LockPath(_dir), SnapshotUnderLock, LockTimeoutMs); }
        catch (TimeoutException) { return Array.Empty<TargetDescriptor>(); }

        var live = new List<TargetDescriptor>(candidates.Count);
        foreach (var (file, d) in candidates)
        {
            var pid = d.ProcessIdNormalized;
            var process = _probe(pid);
            if (process.State == ProcessState.Gone || (process.StartUtc is { } observed && d.ProcessStartUtc is { } recorded
                && (observed - recorded.ToUniversalTime()).Duration() > StartTolerance))
            {
                TryDeleteProvenDead(_dir, file, d.AuthToken!);
                continue;
            }
            d.ObservedStartUtc = process.StartUtc;
            d.IdentityVerified = process.StartUtc != null && d.ProcessStartUtc != null;
            live.Add(d);
        }
        return Sort(live);
    }

    internal static string LockPath(string directory) => Path.Combine(directory, ".target-registry");

    private List<(string File, TargetDescriptor Descriptor)> SnapshotUnderLock()
    {
        var candidates = new List<(string File, TargetDescriptor Descriptor)>();
        if (!Directory.Exists(_dir)) return candidates;
        foreach (var file in Directory.EnumerateFiles(_dir, "*.json"))
        {
            TargetDescriptor? d;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > 64 * 1024) continue;
                using var reader = new StreamReader(stream);
                d = JsonConvert.DeserializeObject<TargetDescriptor>(reader.ReadToEnd());
            }
            catch { continue; } // Unparseable: not live, never deleted.
            if (d is null) continue;
            if (!IsNavisworksManage(d)) continue;
            if (d.Year is < 2022 or > 2027) continue;
            var pid = d.ProcessIdNormalized;
            if (pid <= 0 || string.IsNullOrEmpty(d.AuthToken) || d.Port <= 0) continue;
            candidates.Add((file, d));
        }
        return candidates;
    }

    /// <summary>BW-TARGET-001 §6.3: newest year, then newest process start (missing last), then highest PID.</summary>
    public static IReadOnlyList<TargetDescriptor> Sort(IEnumerable<TargetDescriptor> targets)
        => targets
            .OrderByDescending(t => t.Year)
            .ThenByDescending(t => t.ProcessStartUtc.HasValue)
            .ThenByDescending(t => t.ProcessStartUtc)
            .ThenByDescending(t => t.ProcessIdNormalized)
            .ToList();

    private static bool IsNavisworksManage(TargetDescriptor d)
        => string.Equals(d.HostApp, "navisworks", StringComparison.OrdinalIgnoreCase)
            || (d.HostApp == null && string.Equals(d.HostProduct, "Manage", StringComparison.OrdinalIgnoreCase));

    private static void TryDeleteProvenDead(string dir, string file, string authToken)
    {
        try
        {
            BoundedLogFile.WithLock(LockPath(dir), () =>
            {
                if (!File.Exists(file)) return true;
                // Re-read under the registry lock: a restarted host may already have replaced it.
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    var current = JsonConvert.DeserializeObject<TargetDescriptor>(reader.ReadToEnd())?.AuthToken;
                    if (!TokenComparison.FixedTimeEquals(current, authToken)) return true;
                }
                File.Delete(file);
                return true;
            }, LockTimeoutMs);
        }
        catch { }
    }
}

public enum ProcessState { Alive, Gone, Unknown }

/// <summary>Observed process state. <see cref="StartUtc"/> is null when it cannot be read.</summary>
public readonly struct ProcessProbe
{
    public ProcessProbe(ProcessState state, DateTime? startUtc) { State = state; StartUtc = startUtc; }
    public ProcessState State { get; }
    public DateTime? StartUtc { get; }

    public static ProcessProbe Read(int pid)
    {
        if (pid <= 0) return new ProcessProbe(ProcessState.Gone, null);
        System.Diagnostics.Process process;
        try { process = System.Diagnostics.Process.GetProcessById(pid); }
        catch (ArgumentException) { return new ProcessProbe(ProcessState.Gone, null); }
        catch { return new ProcessProbe(ProcessState.Unknown, null); }
        using (process)
        {
            try { if (process.HasExited) return new ProcessProbe(ProcessState.Gone, null); }
            catch { return new ProcessProbe(ProcessState.Unknown, null); } // Access denied: treat as alive.
            try { return new ProcessProbe(ProcessState.Alive, process.StartTime.ToUniversalTime()); }
            catch { return new ProcessProbe(ProcessState.Alive, null); }
        }
    }
}
