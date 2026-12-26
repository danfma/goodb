using System.Security.Cryptography;
using System.Text;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>What a person writes by hand for one database, in a migration of a chain.</summary>
internal interface IChainWriter
{
    /// <summary>The database, as a <c>sql</c> block names it.</summary>
    string Dialect { get; }

    /// <summary>The SQL of the <c>run</c> of a <c>declare</c>.</summary>
    string Declaration(IReadOnlyList<ReplayStep> steps, NamingConvention convention);

    /// <summary>What fills each column that may hold no value and is required at the end.</summary>
    string Values(IReadOnlyList<PhysicalTable> now, IReadOnlyList<PhysicalTable> final);

    /// <summary>The smallest of what a fill draws from for a column of the type.</summary>
    string FirstFilled(string type);
}

/// <summary>What a person writes for PostgreSQL.</summary>
internal sealed class PostgreSqlChainWriter : IChainWriter
{
    public static PostgreSqlChainWriter Instance { get; } = new();

    public string Dialect => "postgres";

    public string Declaration(IReadOnlyList<ReplayStep> steps, NamingConvention convention) =>
        ChainDeclaration.Write(steps, convention);

    public string FirstFilled(string type) =>
        type switch
        {
            "String" => "\"f1\"",
            "Char" => "\"a\"",
            "Uuid" => $"\"{Enumerable.Range(1, 40).Select(Hashed).Min(StringComparer.Ordinal)}\"",
            _ => "1",
        };

    // What fills each column that is there, may hold no value, and is required at the end of the migration.
    public string Values(IReadOnlyList<PhysicalTable> now, IReadOnlyList<PhysicalTable> final)
    {
        var renderer = PostgreSqlRenderer.Instance;
        var sql = new List<string> { "SELECT 1;" };

        foreach (var table in final)
        {
            if (now.FirstOrDefault(x => x.Id == table.Id) is not { } present)
            {
                continue;
            }

            var name = renderer.QualifyTable(present.Declared.Table);
            var filled = new List<(ColumnDef Column, bool IsUnique)>();
            var fills = new List<string>();

            foreach (
                var column in table.Columns.Where(x =>
                    x.Definition.NotNull && !x.Definition.IsGenerated
                )
            )
            {
                if (present.Column(column.Member) is not { Definition.NotNull: false } old)
                {
                    continue;
                }

                var isUnique = table.Constraints.Any(x =>
                    x.Kind is ConstraintIrKind.Unique or ConstraintIrKind.PrimaryKey
                    && x.Columns is [var only]
                    && only == column.Definition.Name
                );

                var key = table.ForeignKeys.FirstOrDefault(x =>
                    x.Definition.Columns[0].Column == column.Definition.Name
                );

                if (key is null)
                {
                    filled.Add((old.Definition, isUnique));
                }

                fills.Add(
                    key is null
                        ? ChainFill.Values(
                            name,
                            old.Definition.Name,
                            renderer.TypeName(old.Definition.DslType.Name),
                            isUnique
                        )
                        : ChainFill.Reference(
                            name,
                            old.Definition.Name,
                            renderer.QualifyTable(key.Definition.References),
                            key.Definition.Columns[0].Referenced,
                            isUnique
                        )
                );
            }

            sql.AddRange(Satisfying(name, present.Constraints, filled, fills));
        }

        return string.Join('\n', sql);
    }

    // A check(a != b) that the values of a fill may break is taken away while the rows are filled and made different.
    private static IEnumerable<string> Satisfying(
        string table,
        IReadOnlyList<ConstraintDef> constraints,
        IReadOnlyList<(ColumnDef Column, bool IsUnique)> filled,
        IReadOnlyList<string> fills
    )
    {
        var renderer = PostgreSqlRenderer.Instance;
        var dropped = new List<string>();
        var unequal = new List<string>();
        var added = new List<string>();

        foreach (var check in constraints)
        {
            if (
                ChainDeclaration.Compared(check) is not { } compared
                || filled.FirstOrDefault(x =>
                    x.Column.Name == compared.Right || x.Column.Name == compared.Left
                )
                    is not { Column: { } column } fill
            )
            {
                continue;
            }

            var other = column.Name == compared.Right ? compared.Left : compared.Right;
            var constraint = renderer.Quote(check.Name);

            dropped.Add($"ALTER TABLE {table} DROP CONSTRAINT {constraint};");

            var made = ChainFill.Unequal(
                table,
                other,
                column.Name,
                ChainFill.CandidatesOf(renderer.TypeName(column.DslType.Name)),
                fill.IsUnique,
                ChainDeclaration.NoValuesLeft
            );

            unequal.Add($"DO $unequal$ BEGIN {made} END $unequal$;");

            added.Add(
                $"ALTER TABLE {table} ADD CONSTRAINT {constraint} CHECK ({renderer.CheckCondition(check)});"
            );
        }

        return [.. dropped, .. fills, .. unequal, .. added];
    }

    // As PostgreSQL's md5() gives it to 'ChainFill': nothing is protected by it.
#pragma warning disable CA5351
    private static string Hashed(int number) =>
        Convert
            .ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes($"f{number}")))
            .Insert(8, "-")
            .Insert(13, "-")
            .Insert(18, "-")
            .Insert(23, "-");
#pragma warning restore CA5351
}
