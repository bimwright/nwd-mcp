using System;
using System.Collections.Generic;
using System.Threading;

namespace Bimwright.Nwd.Shared.Infrastructure;

public sealed class NwdCommandContext
{
    public bool ReadOnly { get; init; }
    public bool EnableSendCode { get; init; }
    public bool EnableToolBaker { get; init; } = true;
    public bool EnableAdaptiveBake { get; init; } = true;
    public int NavisworksYear { get; init; }
    public string? TargetId { get; init; }
    public IReadOnlyDictionary<string, INwdCommand>? Commands { get; init; }
    public CancellationToken CancellationToken { get; init; }

    /// <summary>The gateway's document confirmation for this request (null from older gateways).</summary>
    public DocumentTargetEnvelope? DocumentTarget { get; init; }

    /// <summary>Reads the open document. Navisworks UI thread only; null outside a host (offline tests).</summary>
    public Func<DocumentStamp>? ReadDocument { get; init; }

    /// <summary>
    /// When the caller stops waiting (its timeout, less a margin for the reply). Long walks check
    /// <see cref="PastDeadline"/> and return what they have, so Navisworks is not kept busy for nobody.
    /// </summary>
    public DateTime DeadlineUtc { get; init; } = DateTime.MaxValue;
    /// <summary>The caller's timeout, for HOST_BUSY / TIMEOUT messages.</summary>
    public int TimeoutMs { get; init; }

    public bool PastDeadline => DateTime.UtcNow >= DeadlineUtc;

    /// <summary>Caller timeout minus a reply margin, counted from when the request was read.</summary>
    public static DateTime DeadlineFor(DateTime receivedUtc, int timeoutMs)
        => receivedUtc.AddMilliseconds(Math.Max(1000, timeoutMs - 2000));
}
