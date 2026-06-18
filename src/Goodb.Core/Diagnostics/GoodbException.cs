namespace Goodb.Core.Diagnostics;

/// <summary>
/// Base type for runtime errors raised by Goodb. Messages are actionable: they state what failed,
/// why, and the next corrective step (spec FR-028).
/// </summary>
public class GoodbException : Exception
{
    /// <summary>Initializes a new instance.</summary>
    public GoodbException() { }

    /// <summary>Initializes a new instance with a message.</summary>
    /// <param name="message">The actionable error message.</param>
    public GoodbException(string message)
        : base(message) { }

    /// <summary>Initializes a new instance with a message and inner exception.</summary>
    /// <param name="message">The actionable error message.</param>
    /// <param name="innerException">The underlying cause.</param>
    public GoodbException(string message, Exception innerException)
        : base(message, innerException) { }
}
