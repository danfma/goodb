using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>What the person did with a migration.</summary>
/// <param name="IsLeftOut">Something was taken out, which the schema then has and the migrations do not.</param>
/// <param name="HasNoRowToReference">A required reference has no row that it can point at, so the chain ends there.</param>
internal sealed record PersonReport(bool IsLeftOut, bool HasNoRowToReference);

/// <summary>
/// Writes, by the rules of the chains, what a migration of <c>create</c> leaves to a person: each <c>= todo</c>, the
/// values that a <c>todo;</c> asks for before a member is required, and the SQL of a <c>declare</c>. A <c>todo;</c> of
/// what was not written is taken out.
/// </summary>
internal static partial class ChainPerson
{
    private const string Fill = "postgres::sql { SELECT 'zz_fill' }";
    private const string Declaration = "postgres::sql { SELECT 'zz_declare' }";

    /// <param name="directory">The directory of the migrations.</param>
    /// <param name="file">The migration to complete.</param>
    /// <param name="keys">By module, entity and member, what one of the rows holds: what fills a reference.</param>
    public static PersonReport Complete(
        string directory,
        string file,
        IReadOnlyDictionary<string, ChainKey> keys
    )
    {
        var assigned = Assigned(directory, file, keys);
        var lines = assigned.Text.Split('\n').ToList();
        var isLeftOut = false;

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Trim() != "todo;")
            {
                continue;
            }

            var indent = lines[i][..^lines[i].TrimStart().Length];
            var first = i;

            while (
                first > 0 && lines[first - 1].TrimStart().StartsWith("//", StringComparison.Ordinal)
            )
            {
                first--;
            }

            if (lines[first..i].Any(x => x.Contains("Give each row", StringComparison.Ordinal)))
            {
                lines[i] = indent + Fill;
            }
            else if (i > 0 && lines[i - 1].TrimEnd().EndsWith("run {", StringComparison.Ordinal))
            {
                lines[i] = indent + Declaration;
            }
            else
            {
                lines.RemoveRange(first, i - first + 1);
                i = first - 1;
                isLeftOut = true;
            }
        }

        Save(directory, file, string.Join('\n', lines));
        WriteSql(directory, file);

        return new PersonReport(isLeftOut, assigned.HasNoRowToReference);
    }

    // Each '= todo' with the literal of its type; the one of a reference is a key of the type that its target has at
    // that statement, which a 'declare' of the same file may have changed.
    private static (string Text, bool HasNoRowToReference) Assigned(
        string directory,
        string file,
        IReadOnlyDictionary<string, ChainKey> keys
    )
    {
        var text = File.ReadAllText(file);

        if (!Assignment().IsMatch(text))
        {
            return (text, false);
        }

        var hasNoRowToReference = false;
        var read = ReplayedDirectory.Read(new MigrationDirectory(directory).Read(), project: null);

        var steps = read
            .Replay.Steps.Where(x => Path.GetFileName(x.File.Path) == Path.GetFileName(file))
            .ToList();

        var written = Assignment()
            .Replace(
                text,
                x =>
                {
                    var type = x.Groups["type"].Value;

                    var line = text.AsSpan(0, x.Index).Count('\n');
                    var module = ModuleLine().Matches(text[..x.Index]).LastOrDefault();
                    var target = $"{module?.Groups["module"].Value}.{type}";

                    var at = steps.LastOrDefault(y =>
                        y.Statement.Location.LineSpan.Start.Line <= line
                    );

                    var literal = at is null
                        ? Literal(type)
                        : LiteralOf(type, target, at.After, read.Convention, keys);

                    hasNoRowToReference |= literal is null;

                    return $": {type}{x.Groups["rest"].Value}{literal ?? "todo"}";
                }
            );

        return (written, hasNoRowToReference);
    }

    // Null for a reference to an entity that had no table before the migration, which no row can satisfy.
    private static string? LiteralOf(
        string type,
        string target,
        SchemaState state,
        NamingConvention convention,
        IReadOnlyDictionary<string, ChainKey> keys
    )
    {
        var table = PhysicalLowering
            .TablesOf(state, [], convention)
            .FirstOrDefault(x => x.Declared.Entity == target);

        if (table is not { KeyMembers: [var member] })
        {
            return Literal(type);
        }

        if (!keys.Keys.Any(x => x.StartsWith($"{table.Id}.", StringComparison.Ordinal)))
        {
            return null;
        }

        var keyType = table.Column(member)!.Definition.DslType.Name;

        // Without a value of before, the first that a 'declare' gives the rows of a column that it fills.
        if (
            keys.GetValueOrDefault($"{table.Id}.{member}") is not { } row
            || (row.Type != keyType && !TypeWidening.Allows(row.Type, keyType))
        )
        {
            return FirstFilled(keyType);
        }

        return keyType is "String" or "Char" or "Uuid" ? $"\"{row.Value}\"" : row.Value;
    }

    // The smallest of what 'ChainFill' draws from for a column of the type.
    private static string FirstFilled(string type) =>
        type switch
        {
            "String" => "\"f1\"",
            "Char" => "\"a\"",
            "Uuid" => $"\"{Enumerable.Range(1, 40).Select(Hashed).Min(StringComparer.Ordinal)}\"",
            _ => "1",
        };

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

    private static void WriteSql(string directory, string file)
    {
        var text = File.ReadAllText(file);

        if (
            !text.Contains(Fill, StringComparison.Ordinal)
            && !text.Contains(Declaration, StringComparison.Ordinal)
        )
        {
            return;
        }

        var read = ReplayedDirectory.Read(new MigrationDirectory(directory).Read(), project: null);

        var steps = read
            .Replay.Steps.Where(x => Path.GetFileName(x.File.Path) == Path.GetFileName(file))
            .ToList();

        var declared = steps.Where(x => x.Statement is Declare).ToList();

        if (declared.Count > 0)
        {
            text = text.Replace(
                Declaration,
                Block(ChainDeclaration.Write(declared, read.Convention)),
                StringComparison.Ordinal
            );
        }

        var filled = steps.FindIndex(x =>
            x.Statement is SqlBlock sql && sql.Body.Contains("zz_fill", StringComparison.Ordinal)
        );

        if (filled >= 0)
        {
            var now = PhysicalLowering.TablesOf(
                steps[filled].After,
                steps.Skip(filled + 1).Select(x => x.After),
                read.Convention
            );
            var final = ChainDeclaration.AsKept(
                PhysicalLowering.TablesOf(steps[^1].After, [], read.Convention)
            );
            text = text.Replace(Fill, Block(Values(now, final)), StringComparison.Ordinal);
        }

        Save(directory, file, text);
    }

    // What fills each column that is there, may hold no value, and is required at the end of the migration.
    private static string Values(
        IReadOnlyList<PhysicalTable> now,
        IReadOnlyList<PhysicalTable> final
    )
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

    private static string Block(string sql) => $"postgres::sql {{\n{sql}\n}}";

    private static void Save(string directory, string file, string text)
    {
        File.WriteAllText(file, text);
        new LockHashRewriter(new AuthoredDirectory(directory)).Rewrite();
    }

    private static string Literal(string type) =>
        type switch
        {
            "Float" or "Double" => "7.5",
            "String" or "Char" => "\"z\"",
            "Bool" => "true",
            "Uuid" => "\"00000000-0000-0000-0000-000000000007\"",
            "DateTime" => "\"2000-01-07T00:00:00Z\"",
            _ => "7",
        };

    [GeneratedRegex(@"^\s*module (?<module>\w+);", RegexOptions.Multiline)]
    private static partial Regex ModuleLine();

    // The annotations of a member stand between its type and its value, and may go on lines of their own.
    [GeneratedRegex(
        @": (?<type>\w+)(?<rest>\??(?:\s+@\w+(?:\((?:[^()""]|""[^""]*"")*\))?)*\s*= )todo\b"
    )]
    private static partial Regex Assignment();
}
