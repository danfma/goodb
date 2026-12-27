using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>The statement that creates a policy of some roles (065), which the database has to have.</summary>
internal sealed record RolePolicyChangeSql(
    IReadOnlyList<RoleName> Roles,
    string Statement,
    StatementSource Source
) : ChangeSql(Statement, Source);
