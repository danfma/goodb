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

namespace Goodb.Providers.ConformanceTests.Chains;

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
    /// <param name="keys">By the name of an entity with its module, the key of one of its rows, as a literal: what fills a reference.</param>
    /// <returns>Whether something was taken out, which the schema then has and the migrations do not.</returns>
    public static bool Complete(
        string directory,
        string file,
        IReadOnlyDictionary<string, string> keys
    )
    {
        var lines = File.ReadAllText(file).Split('\n').ToList();
        var isLeftOut = false;
        var module = "";

        for (var i = 0; i < lines.Count; i++)
        {
            if (ModuleLine().Match(lines[i]) is { Success: true } named)
            {
                module = named.Groups["module"].Value;
            }

            lines[i] = Assignment()
                .Replace(
                    lines[i],
                    x =>
                        $": {x.Groups["type"].Value}{x.Groups["mark"].Value} = {Literal(x.Groups["type"].Value, module, keys)}"
                );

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

        return isLeftOut;
    }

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
                    x.Definition.Column == column.Definition.Name
                );

                sql.Add(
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
                            key.Definition.ReferencedColumn,
                            isUnique
                        )
                );
            }
        }

        return string.Join('\n', sql);
    }

    private static string Block(string sql) => $"postgres::sql {{\n{sql}\n}}";

    private static void Save(string directory, string file, string text)
    {
        File.WriteAllText(file, text);
        new LockHashRewriter(new AuthoredDirectory(directory)).Rewrite();
    }

    private static string Literal(
        string type,
        string module,
        IReadOnlyDictionary<string, string> keys
    ) =>
        type switch
        {
            "Byte" or "Short" or "Int" or "Long" or "Decimal" => "7",
            "Float" or "Double" => "7.5",
            "String" or "Char" => "\"z\"",
            "Bool" => "true",
            "Uuid" => "\"00000000-0000-0000-0000-000000000007\"",
            // A reference: with no row to refer to, any key, which the rows then refuse.
            _ => keys.GetValueOrDefault($"{module}.{type}", "1"),
        };

    [GeneratedRegex(@"^\s*module (?<module>\w+);")]
    private static partial Regex ModuleLine();

    [GeneratedRegex(@": (?<type>\w+)(?<mark>\??) = todo\b")]
    private static partial Regex Assignment();
}
