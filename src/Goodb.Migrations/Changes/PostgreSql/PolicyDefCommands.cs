using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Changes.PostgreSql;

internal static class PolicyDefCommands
{
    /// <summary>The commands that a policy is for, as the catalogue of PostgreSQL is asked with them (069).</summary>
    public static PolicyCommands Commands(this PolicyDef policy) =>
        policy.Command switch
        {
            PolicyCommand.Select => PolicyCommands.Select,
            PolicyCommand.Insert => PolicyCommands.Insert,
            PolicyCommand.Update => PolicyCommands.Update,
            PolicyCommand.Delete => PolicyCommands.Delete,
            null => PolicyCommands.All,
            var other => throw new InvalidOperationException($"'{other}' is no command."),
        };
}
