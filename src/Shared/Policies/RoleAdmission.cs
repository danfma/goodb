using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Policies;

/// <summary>
/// What a session without the values of a table is told of one command on it (065, 069): the engine and the PostgreSQL
/// session decide it the same way.
/// </summary>
internal static class RoleAdmission
{
    /// <summary>The part of a refusal that names the command; nothing where it is asked about every command.</summary>
    public static string Needing(PolicyCommands command) =>
        command == PolicyCommands.All
            ? ""
            : $", which '{command.ToString().ToLowerInvariant()}' needs here";

    /// <summary>
    /// The question that the database has to answer about the role, or the refusal where no role could run the command.
    /// </summary>
    public static TableLeftToRole LeftToRole(
        PolicedTable table,
        PolicyCommands command,
        string refusal,
        bool databaseHasRoles
    ) =>
        databaseHasRoles && table.RolesWithoutValues(command).Any()
            ? new TableLeftToRole(table, refusal) { Command = command }
            : throw new InvalidOperationException(refusal);
}
