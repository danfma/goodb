namespace Goodb.Abstractions.Sessions;

/// <summary>
/// Thrown when a key is written to a reference that shares members of its owner, as
/// <c>student: Student(tenant_id: tenant_id)</c>, and a shared part of the key is not the value of the row. No row is
/// written. The message names the entity, the reference and the member, and no value.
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
        : base(
            $"The key given to '{reference}' of '{entity}' does not share '{member}' with the row. "
                + "Nothing was written.",
            innerException
        )
    {
        Entity = entity;
        Reference = reference;
        Member = member;
    }

    /// <summary>The entity that was written, as <c>module.Entity</c>.</summary>
    public string Entity { get; }

    /// <summary>The reference that was given the key.</summary>
    public string Reference { get; }

    /// <summary>The member of the entity that the reference shares.</summary>
    public string Member { get; }
}
