using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>
/// What PostgreSQL writes as a call or as a value and has only in its syntax (#338). The name of a declared function is
/// written quoted, and a quoted name is never one of these: the server says that no such function exists.
/// </summary>
/// <remarks>
/// They are the expressions that its grammar counts as functions, less those that <c>pg_catalog</c> has too, in
/// PostgreSQL 14 or a later one: <c>extract</c>, <c>json_object</c>, <c>normalize</c>, <c>overlay</c>, <c>position</c>,
/// <c>substring</c>, <c>xmlexists</c>, <c>current_schema</c>, <c>current_user</c>, <c>session_user</c> and
/// <c>system_user</c>. <c>json</c> is none either: a quoted name of a type, called with one value, is a cast to it.
/// </remarks>
internal static class PostgreSqlSyntaxForms
{
    private const string SystemSchema = "pg_catalog";

    // Each with what to write in its place, or null where GoodbQL has nothing that gives the same.
    private static readonly Dictionary<string, string?> Replacements = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["cast"] = "'a as Type'",
        ["coalesce"] = "'a ?? b'",
        ["current_catalog"] = "the function 'postgres::\"current_database\"'",
        ["current_date"] = "'(std::now() in zone tz).date'",
        ["current_role"] = "the function 'postgres::\"current_user\"'",
        ["current_time"] = null,
        ["current_timestamp"] = "'std::now()'",
        ["greatest"] = "'a > b ? a : b', where neither is missing",
        ["grouping"] = null,
        ["json_array"] = null,
        ["json_arrayagg"] = null,
        ["json_exists"] = null,
        ["json_objectagg"] = null,
        ["json_query"] = null,
        ["json_scalar"] = null,
        ["json_serialize"] = null,
        ["json_table"] = null,
        ["json_value"] = null,
        ["least"] = "'a < b ? a : b', where neither is missing",
        ["localtime"] = null,
        ["localtimestamp"] = "'std::now() in zone tz'",
        ["merge_action"] = null,
        ["nullif"] = "'a == b ? null : a', where the value is assigned",
        ["treat"] = null,
        ["trim"] = "the function 'postgres::\"btrim\"', or 'a.Trim()' for every white space",
        ["user"] = "the function 'postgres::\"current_user\"'",
        ["xmlattributes"] = null,
        ["xmlconcat"] = null,
        ["xmlelement"] = null,
        ["xmlforest"] = null,
        ["xmlnamespaces"] = null,
        ["xmlparse"] = null,
        ["xmlpi"] = null,
        ["xmlroot"] = null,
        ["xmlserialize"] = null,
        ["xmltable"] = null,
    };

    // Those of them that SQLite has as functions of its own, which a test asks it.
    private static readonly HashSet<string> AlsoOfSqlite = new(StringComparer.OrdinalIgnoreCase)
    {
        "coalesce",
        "current_date",
        "current_time",
        "current_timestamp",
        "json_array",
        "nullif",
        "trim",
    };

    public static IReadOnlyCollection<string> Names => Replacements.Keys;

    public static IReadOnlyCollection<string> NamesOfSqlite => AlsoOfSqlite;

    /// <summary>
    /// What is wrong with <paramref name="target"/> on PostgreSQL, with what to write, or null. A name in a schema of the
    /// user is a function of theirs.
    /// </summary>
    public static string? ProblemOf(FunctionTarget target)
    {
        var name = target.Name;

        if (
            target.Database is { } database && database != DatabaseName.PostgreSql
            || name.Schema is not (null or SystemSchema)
            || !Replacements.TryGetValue(name.Name, out var replacement)
        )
        {
            return null;
        }

        var instead = replacement is null ? string.Empty : $"write {replacement}; ";

        var ofSqlite = AlsoOfSqlite.Contains(name.Name)
            ? "one of SQLite"
            : "one that the application registers with SQLite";

        var forSqlite =
            target.Database is null && name.Schema is null
                ? $", and {ofSqlite} as 'sqlite::\"{name.Name}\"'"
                : string.Empty;

        return $"'{name.Name}' is syntax of PostgreSQL, which has no function of that name; {instead}"
            + $"a function of your own is named with its schema, as 'postgres::\"public.{name.Name}\"'{forSqlite}";
    }
}
