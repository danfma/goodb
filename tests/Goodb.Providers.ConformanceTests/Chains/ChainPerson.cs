using System.Text.RegularExpressions;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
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
    /// <param name="directory">The directory of the migrations.</param>
    /// <param name="file">The migration to complete.</param>
    /// <param name="keys">By module, entity and member, what one of the rows holds: what fills a reference.</param>
    /// <param name="writer">What the person writes for the database of the chain.</param>
    public static PersonReport Complete(
        string directory,
        string file,
        IReadOnlyDictionary<string, ChainKey> keys,
        IChainWriter writer
    )
    {
        var assigned = Assigned(directory, file, keys, writer);
        var lines = assigned.Text.Split('\n').ToList();
        var isLeftOut = false;

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Trim() != "todo")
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
                lines[i] = indent + Placeholder(writer, "zz_fill");
            }
            else if (i > 0 && lines[i - 1].TrimEnd().EndsWith("run {", StringComparison.Ordinal))
            {
                lines[i] = indent + Placeholder(writer, "zz_declare");
            }
            else
            {
                lines.RemoveRange(first, i - first + 1);
                i = first - 1;
                isLeftOut = true;
            }
        }

        Save(directory, file, string.Join('\n', lines));
        WriteSql(directory, file, writer);

        return new PersonReport(isLeftOut, assigned.HasNoRowToReference);
    }

    // Each '= todo' with the literal of its type; the one of a reference is a key of the type that its target has at
    // that statement, which a 'declare' of the same file may have changed.
    private static (string Text, bool HasNoRowToReference) Assigned(
        string directory,
        string file,
        IReadOnlyDictionary<string, ChainKey> keys,
        IChainWriter writer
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
                        : LiteralOf(type, target, at.After, read.Convention, keys, writer);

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
        IReadOnlyDictionary<string, ChainKey> keys,
        IChainWriter writer
    )
    {
        var table = PhysicalLowering
            .TablesOf(state, [], convention, earlier: [])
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
            return writer.FirstFilled(keyType);
        }

        return keyType is "String" or "Char" or "Uuid" ? $"\"{row.Value}\"" : row.Value;
    }

    private static void WriteSql(string directory, string file, IChainWriter writer)
    {
        var text = File.ReadAllText(file);
        var fill = Placeholder(writer, "zz_fill");
        var declaration = Placeholder(writer, "zz_declare");

        if (
            !text.Contains(fill, StringComparison.Ordinal)
            && !text.Contains(declaration, StringComparison.Ordinal)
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
                declaration,
                Block(writer, writer.Declaration(declared, read.Convention)),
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
                read.Convention,
                earlier: []
            );

            var final = ChainDeclaration.AsKept(
                PhysicalLowering.TablesOf(steps[^1].After, [], read.Convention, earlier: [])
            );

            text = text.Replace(
                fill,
                Block(writer, writer.Values(now, final)),
                StringComparison.Ordinal
            );
        }

        Save(directory, file, text);
    }

    private static string Placeholder(IChainWriter writer, string mark) =>
        $"{writer.Dialect}::sql {{ SELECT '{mark}' }}";

    private static string Block(IChainWriter writer, string sql) =>
        $"{writer.Dialect}::sql {{\n{sql}\n}}";

    private static void Save(string directory, string file, string text)
    {
        File.WriteAllText(file, text);
        new LockRefresh(new AuthoredDirectory(directory)).Run();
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

    [GeneratedRegex(@"^\s*module (?<module>\w+);?\s*$", RegexOptions.Multiline)]
    private static partial Regex ModuleLine();

    // The annotations of a member stand between its type and its value, and may go on lines of their own.
    [GeneratedRegex(
        @": (?<type>\w+)(?<rest>\??(?:\s+@\w+(?:\((?:[^()""]|""[^""]*"")*\))?)*\s*= )todo\b"
    )]
    private static partial Regex Assignment();
}
