using System.Collections.Generic;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>
/// Renders a dialect-neutral <see cref="MigrationOperation"/> to provider DDL at runtime (Feature 014).
/// The build-time <c>Ir/Dialects</c> renderers live in the netstandard2.0 analyzer and are not
/// runtime-referencable, so migration operations (computed at tool-run time) render here. The type/name
/// mappings mirror the generator's exactly (see <see cref="DdlTypeMap"/>) so a column added by a
/// migration is byte-equivalent to the same column created from scratch (FR-013 / SC-002).
/// </summary>
public interface IMigrationDdlRenderer
{
    /// <summary>The dialect this renderer targets.</summary>
    DialectId Dialect { get; }

    /// <summary>
    /// Renders <paramref name="operation"/> to a single DDL statement, or <see langword="null"/> when the
    /// dialect cannot express it (reported as unsupported-for-provider rather than emitting invalid SQL).
    /// </summary>
    /// <param name="operation">The neutral operation.</param>
    /// <returns>The DDL text, or <see langword="null"/> if unsupported for this provider.</returns>
    string? Render(MigrationOperation operation);

    /// <summary>
    /// Renders the statements of a whole migration, in the order to run them. Where a dialect adds foreign keys to
    /// tables that exist, they come last, so that every table and column they name is there (024); those of a created
    /// table are only reachable this way, since <see cref="Render"/> gives its <c>CREATE TABLE</c> alone.
    /// </summary>
    /// <param name="operations">The operations of one migration.</param>
    /// <returns>The statements.</returns>
    IReadOnlyList<MigrationStatement> RenderAll(IReadOnlyList<MigrationOperation> operations);
}

/// <summary>Resolves the renderer for a dialect.</summary>
public static class MigrationDdlRenderers
{
    /// <summary>Returns the renderer for <paramref name="dialect"/>.</summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The matching renderer.</returns>
    /// <exception cref="System.ArgumentOutOfRangeException">No renderer for the dialect.</exception>
    public static IMigrationDdlRenderer For(DialectId dialect) =>
        dialect switch
        {
            DialectId.PostgreSql => new PostgreSqlMigrationDdl(),
            DialectId.Sqlite => new SqliteMigrationDdl(),
            _ => throw new System.ArgumentOutOfRangeException(nameof(dialect), dialect, null),
        };
}
