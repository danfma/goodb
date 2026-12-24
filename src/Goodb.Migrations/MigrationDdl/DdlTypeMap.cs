using System.Collections.Generic;

namespace Goodb.Migrations.MigrationDdl;

/// <summary>
/// GoodbQL value-type → SQL type maps, kept byte-identical to the generator's build-time renderers
/// (<c>src/Goodb.SourceGeneration/Ir/Dialects/{PostgreSqlRenderer,SqliteRenderer}.cs</c>). A parity
/// test guards against drift (FR-013 / SC-002: a migration-added column must match a from-scratch one).
/// </summary>
internal static class DdlTypeMap
{
    internal static readonly IReadOnlyDictionary<string, string> PostgreSql = new Dictionary<
        string,
        string
    >(System.StringComparer.Ordinal)
    {
        ["String"] = "text",
        ["Char"] = "text",
        ["Byte"] = "smallint",
        ["Short"] = "smallint",
        ["Int"] = "integer",
        ["Long"] = "bigint",
        ["Float"] = "real",
        ["Double"] = "double precision",
        ["Decimal"] = "numeric",
        ["Bool"] = "boolean",
        ["Uuid"] = "uuid",
        ["DateTime"] = "timestamptz",
        ["LocalDateTime"] = "timestamp",
        ["Date"] = "date",
        ["Time"] = "time",
        ["Json"] = "jsonb",
        ["JsonText"] = "json",
    };

    internal static readonly IReadOnlyDictionary<string, string> Sqlite = new Dictionary<
        string,
        string
    >(System.StringComparer.Ordinal)
    {
        ["String"] = "TEXT",
        ["Char"] = "TEXT",
        ["Byte"] = "INTEGER",
        ["Short"] = "INTEGER",
        ["Int"] = "INTEGER",
        ["Long"] = "INTEGER",
        ["Float"] = "REAL",
        ["Double"] = "REAL",
        ["Decimal"] = "TEXT COLLATE goodb_decimal",
        ["Bool"] = "INTEGER",
        ["Uuid"] = "TEXT",
        ["DateTime"] = "TEXT",
        ["LocalDateTime"] = "TEXT",
        ["Date"] = "TEXT",
        ["Time"] = "TEXT",
        ["Json"] = "TEXT",
        ["JsonText"] = "TEXT",
    };
}
