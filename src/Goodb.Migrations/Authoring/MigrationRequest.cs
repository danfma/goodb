using System.Collections.Generic;
using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations.Authoring;

/// <summary>What <c>migration create</c> is asked for.</summary>
/// <param name="Sources">The <c>.goql</c> files of the project.</param>
/// <param name="Name">The name of the migration, or null for <c>migration_NNNN</c>.</param>
/// <param name="IsEmpty">Whether the file is left to be written by hand.</param>
internal sealed record MigrationRequest(
    IReadOnlyList<SchemaSource> Sources,
    string? Name = null,
    bool IsEmpty = false
);
