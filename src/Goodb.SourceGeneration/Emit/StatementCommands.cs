using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The commands that PostgreSQL applies the policies of, for a statement and one of the tables it names (069), as the
/// table "Policies Applied by Command Type" of <c>CREATE POLICY</c> says.
/// </summary>
internal static class StatementCommands
{
    /// <param name="statement">The statement.</param>
    /// <param name="table">A table that the statement names, as PostgreSQL statements name it.</param>
    public static IReadOnlyList<PolicyCommand> On(SqlStatement statement, string table) =>
        statement switch
        {
            InsertStatement x when Names(x.Table, table) => OfInsert(x),
            // Goodb asks a 'where' of both, and what it names is read.
            UpdateStatement x when Names(x.Table, table) =>
            [
                PolicyCommand.Select,
                PolicyCommand.Update,
            ],
            DeleteStatement x when Names(x.Table, table) =>
            [
                PolicyCommand.Select,
                PolicyCommand.Delete,
            ],
            SelectBlock x when IsLocked(x, table) => [PolicyCommand.Select, PolicyCommand.Update],
            // A table that a statement only reads.
            InsertStatement
            or UpdateStatement
            or DeleteStatement
            or SelectBlock
            or SelectKeptRowsStatement => [PolicyCommand.Select],
            // A kind of statement that is not judged here asks for everything, so that none runs on a guess.
            _ => PolicyCommandWords.All,
        };

    // An insert reads rows only when it returns columns, resolves a conflict, or computes a next position (081).
    private static List<PolicyCommand> OfInsert(InsertStatement insert) =>
        insert.OnConflict?.Update is not null
            ? [PolicyCommand.Select, PolicyCommand.Insert, PolicyCommand.Update]
        : ReadsRows(insert) ? [PolicyCommand.Select, PolicyCommand.Insert]
        : [PolicyCommand.Insert];

    // A conflict looks at the rows that are there, and so does the position after the highest one.
    private static bool ReadsRows(InsertStatement insert) =>
        insert.Returning is not null
        || insert.OnConflict is not null
        || insert.Values.Any(x => x is NextPositionValue);

    // The block that chooses the page holds the lock, and may be the source of the rows of another one. A row that is
    // locked and not found among its tables is taken to be of any of them.
    private static bool IsLocked(SelectBlock block, string table)
    {
        if (block.Locks.Count == 0)
        {
            return block.From is BlockSource inner && IsLocked(inner.Block, table);
        }

        var tables = block
            .Joins.OfType<SqlJoin>()
            .Select(x => (RowSource)x.Target)
            .Prepend(block.From)
            .OfType<TableSource>()
            .ToList();

        return block
            .Locks.SelectMany(x => x.Aliases)
            .Any(alias =>
                tables.FirstOrDefault(x => (x.Alias ?? x.Table.Name) == alias) is not { } source
                || Names(source.Table, table)
            );
    }

    private static bool Names(TableRef table, string written) =>
        PostgreSqlRenderer.Instance.QualifyTable(table) == written;
}
