using System.Globalization;

namespace Goodb.Abstractions.Sessions;

/// <summary>
/// Thrown when an <c>insert … from … in … matched by … else update</c> receives two items with the same conflict key
/// in one list. Nothing of the statement is written. The message names the entity, the key members, the list parameter
/// and, when known, the zero-based position of the second item — and no value.
/// </summary>
public sealed class DuplicateKeyInListException : Exception
{
    /// <summary>Initializes a new instance.</summary>
    /// <param name="entity">The entity that was written, as <c>module.Entity</c>.</param>
    /// <param name="members">The members of the key that <c>matched by</c> names.</param>
    /// <param name="position">
    /// The zero-based position of the second item with that key, or <see langword="null"/> when the database did not
    /// report it.
    /// </param>
    /// <param name="parameter">The parameter that holds the list, if known.</param>
    /// <param name="innerException">The failure of the database, if any.</param>
    public DuplicateKeyInListException(
        string entity,
        IReadOnlyList<string> members,
        int? position = null,
        string? parameter = null,
        Exception? innerException = null
    )
        : base(MessageOf(entity, members, position, parameter), innerException)
    {
        Entity = entity;
        Members = [.. members];
        Position = position;
    }

    /// <summary>The entity that was written, as <c>module.Entity</c>.</summary>
    public string Entity { get; }

    /// <summary>The members of the key that <c>matched by</c> names.</summary>
    public IReadOnlyList<string> Members { get; }

    /// <summary>
    /// The zero-based position of the second item with that key, or <see langword="null"/> when the database did not
    /// report it.
    /// </summary>
    public int? Position { get; }

    private static string MessageOf(
        string entity,
        IReadOnlyList<string> members,
        int? position,
        string? parameter
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentNullException.ThrowIfNull(members);

        if (members.Count == 0)
        {
            throw new ArgumentException("At least one key member is required.", nameof(members));
        }

        for (var i = 0; i < members.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(members[i]))
            {
                throw new ArgumentException(
                    "Key member names must not be null or whitespace.",
                    nameof(members)
                );
            }
        }

        if (position is { } index)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index, nameof(position));
        }

        var key = string.Join(", ", members);

        var suffix = string.IsNullOrWhiteSpace(parameter)
            ? string.Empty
            : $" (Parameter '{parameter}')";

        return position is { } at
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"The key ({key}) of '{entity}' appears more than once in the list (second item at index {at}). "
                    + $"Nothing was written.{suffix}"
            )
            : $"The key ({key}) of '{entity}' appears more than once in the list. "
                + $"Nothing was written.{suffix}";
    }
}
