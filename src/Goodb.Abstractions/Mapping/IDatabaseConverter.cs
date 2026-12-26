namespace Goodb.Abstractions.Mapping;

/// <summary>
/// Converts between a type of the user and the value that the database holds, for a <c>scalar</c> with
/// <c>@csharp</c>. The generated code calls both methods directly, and demands this interface of the converter so that
/// a wrong one is a compile error. It stands on the type itself, or on a <c>sealed class</c> beside the persistence,
/// so that a domain needs no reference to Goodb.
/// </summary>
/// <remarks>
/// Both methods are pure: the same input gives the same output, with no other effect, and one value may be converted more
/// than once. They are public members of the converter, because the generated code calls them by name on it; an explicit
/// implementation of the interface does not compile there.
/// </remarks>
/// <typeparam name="TValue">The type of the user.</typeparam>
/// <typeparam name="TDatabase">The C# type of the base of the scalar.</typeparam>
public interface IDatabaseConverter<TValue, TDatabase>
{
    /// <summary>The value of the user that stands for what the database holds.</summary>
    /// <param name="value">A value read from the database, never null.</param>
    /// <returns>The value. What it throws reaches the caller as it is.</returns>
    static abstract TValue FromDatabase(TDatabase value);

    /// <summary>What the database holds for a value of the user.</summary>
    /// <param name="value">The value, never null.</param>
    /// <returns>The value to bind. What it throws reaches the caller as it is.</returns>
    static abstract TDatabase ToDatabase(TValue value);
}
