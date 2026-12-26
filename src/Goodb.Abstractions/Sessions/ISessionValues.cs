namespace Goodb.Abstractions.Sessions;

/// <summary>
/// The values that a session of one module holds (041). The generator writes one record per module that declares a
/// <c>session</c>, with every value required.
/// </summary>
public interface ISessionValues
{
    /// <summary>Each value as the setting of the database that holds it.</summary>
    IReadOnlyList<SessionSetting> Settings { get; }
}
