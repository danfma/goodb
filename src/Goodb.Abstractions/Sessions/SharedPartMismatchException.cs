using System.Globalization;

namespace Goodb.Abstractions.Sessions;

/// <summary>
/// Thrown when a key is written to a reference that shares members of its owner, as
/// <c>student: Student by (tenant_id shared, id)</c>, and a shared part of the key is not the value of the row. No row is
/// written. The message names the entity, the reference and the member — and, for an item of a list, its position and
/// list parameter — and no value.
/// </summary>
public sealed class SharedPartMismatchException : Exception
{
    /// <summary>Initializes a new instance.</summary>
    /// <param name="entity">The entity that was written, as <c>module.Entity</c>.</param>
    /// <param name="reference">The reference that was given the key.</param>
    /// <param name="member">The member of the entity that the reference shares.</param>
    public SharedPartMismatchException(string entity, string reference, string member)
        : this(entity, reference, member, innerException: null) { }

    /// <summary>Initializes a new instance for a mismatch that the database found.</summary>
    /// <param name="entity">The entity that was written, as <c>module.Entity</c>.</param>
    /// <param name="reference">The reference that was given the key.</param>
    /// <param name="member">The member of the entity that the reference shares.</param>
    /// <param name="innerException">The failure of the database.</param>
    public SharedPartMismatchException(
        string entity,
        string reference,
        string member,
        Exception? innerException
    )
        : base(MessageOf(entity, reference, member), innerException)
    {
        Entity = entity;
        Reference = reference;
        Member = member;
    }

    /// <summary>Initializes a new instance for a mismatch in an item of a list.</summary>
    /// <param name="entity">The entity that was written, as <c>module.Entity</c>.</param>
    /// <param name="reference">The reference that was given the key.</param>
    /// <param name="member">The member of the entity that the reference shares.</param>
    /// <param name="position">The zero-based position of the item in the list.</param>
    /// <param name="parameter">The parameter that holds the list, if known.</param>
    public SharedPartMismatchException(
        string entity,
        string reference,
        string member,
        int position,
        string? parameter = null
    )
        : base(MessageOf(entity, reference, member, position, parameter))
    {
        Entity = entity;
        Reference = reference;
        Member = member;
        Position = position;
    }

    /// <summary>The entity that was written, as <c>module.Entity</c>.</summary>
    public string Entity { get; }

    /// <summary>The reference that was given the key.</summary>
    public string Reference { get; }

    /// <summary>The member of the entity that the reference shares.</summary>
    public string Member { get; }

    /// <summary>
    /// The zero-based position of the item in the list, or <see langword="null"/> when the write was not from a list
    /// or the database found the mismatch.
    /// </summary>
    public int? Position { get; }

    private static string MessageOf(string entity, string reference, string member) =>
        $"The key given to '{reference}' of '{entity}' does not share '{member}' with the row. "
        + "Nothing was written.";

    private static string MessageOf(
        string entity,
        string reference,
        string member,
        int position,
        string? parameter
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);

        var suffix = string.IsNullOrWhiteSpace(parameter)
            ? string.Empty
            : $" (Parameter '{parameter}')";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"The key given to '{reference}' of '{entity}' for item at index {position} "
                + $"does not share '{member}' with the row. Nothing was written.{suffix}"
        );
    }
}
