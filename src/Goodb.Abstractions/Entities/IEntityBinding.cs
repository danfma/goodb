using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Entities;

/// <summary>
/// The non-generic facet of an entity binding (002 fork): read + schema metadata only. Writes go through
/// authored DQL commands, so there is no change-tracking / snapshot / write member here. Dispatches to
/// generated code with no reflection.
/// </summary>
public interface IEntityBinding
{
    /// <summary>The database schema this entity's table lives in (the module's schema, FR-045).</summary>
    string Schema { get; }

    /// <summary>
    /// The prebuilt <c>CREATE SCHEMA</c> DDL for this entity's module schema in <paramref name="dialect"/>,
    /// or an empty string when the dialect has no schema concept (e.g. SQLite folds it into table names, 005 D5).
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The schema DDL, or empty when not applicable.</returns>
    /// <exception cref="NotSupportedException">
    /// The schema of the entity does not run on the database of <paramref name="dialect"/>.
    /// </exception>
    string CreateSchemaSql(DialectId dialect);

    /// <summary>The prebuilt <c>CREATE TABLE IF NOT EXISTS</c> DDL for this entity in the given dialect (FR-020/FR-045).</summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>
    /// The table DDL rendered for <paramref name="dialect"/>; empty for an external entity, whose table this project
    /// does not create (049).
    /// </returns>
    string CreateTableSql(DialectId dialect);

    /// <summary>
    /// The DDL that adds the foreign keys of this entity's table, run once every table exists (024); empty when it
    /// has none, or when the dialect declares them in <see cref="CreateTableSql"/> (SQLite).
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The DDL, or empty when not applicable.</returns>
    string AddForeignKeysSql(DialectId dialect);

    /// <summary>
    /// The query that returns a row when this entity's table exists, for a dialect that uses
    /// <see cref="AddForeignKeysSql"/>; otherwise empty.
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The query, or empty when not applicable.</returns>
    string TableExistsSql(DialectId dialect);

    /// <summary>
    /// The DDL that turns on the row level security of a new table and creates its policy (041); empty without a
    /// policy, or for a dialect that has none.
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The DDL, or empty when not applicable.</returns>
    string AddPolicySql(DialectId dialect) => "";

    /// <summary>
    /// The table of this entity with its policies (041), or null without one. The roles that those of its
    /// <see cref="PolicedTable.RolePolicies"/> name are what the database has to have (065).
    /// </summary>
    PolicedTable? PolicedTable => null;

    /// <summary>
    /// The DDL that creates the indexes of this entity's table that are not there (063), run once every table exists;
    /// empty without one for the dialect.
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The DDL, or empty when not applicable.</returns>
    string AddIndexesSql(DialectId dialect) => "";
}

/// <summary>
/// The build-time-generated binding between an entity type and the database: no-reflection
/// materialization plus the prebuilt SELECT-by-key statement (reads). One implementation is emitted per
/// entity and registered into <see cref="EntityBindings"/> at module initialization (research §10).
/// Writes are authored DQL commands, not part of the binding (002 fork).
/// </summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
public interface IEntityBinding<TEntity> : IEntityBinding
    where TEntity : class
{
    /// <summary>Materializes an entity from the current reader row (value columns in fixed order).</summary>
    /// <param name="reader">The field reader positioned on a row.</param>
    /// <returns>The materialized (immutable) entity.</returns>
    TEntity Materialize(IFieldReader reader);

    /// <summary>Builds the prebuilt SELECT-by-primary-key statement for the given dialect.</summary>
    /// <param name="dialect">The target dialect (selects the SQL variant).</param>
    /// <param name="key">The primary-key value.</param>
    /// <returns>The parameterized statement.</returns>
    PreparedStatement SelectByKey(DialectId dialect, IEntityKey<TEntity> key);
}
