namespace InventoryAggregation.Core.Abstractions;

/// <summary>Why the inventory source could not produce a complete, trustworthy dataset.</summary>
public enum InventorySourceFailure
{
    /// <summary>Upstream unreachable, or kept failing (5xx, 429, transport errors) after retries.</summary>
    Unavailable,

    /// <summary>Upstream did not answer within the configured time budget.</summary>
    Timeout,

    /// <summary>Upstream rejected our credentials (401/403). A configuration problem on our side.</summary>
    Unauthorized,

    /// <summary>Upstream rejected the request itself (other 4xx). Most likely a bug or contract change.</summary>
    RequestRejected,

    /// <summary>Upstream answered with a body we could not read (malformed or unexpected JSON).</summary>
    InvalidResponse,

    /// <summary>Upstream answered, but the pages do not add up to a complete, consistent dataset.</summary>
    InconsistentData,
}

public sealed class InventorySourceException : Exception
{
    public InventorySourceException(InventorySourceFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    public InventorySourceFailure Failure { get; }
}
