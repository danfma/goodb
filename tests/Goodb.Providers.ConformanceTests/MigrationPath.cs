using System.Text.RegularExpressions;
using Goodb.Language.Tests.Replay;
using Goodb.Language.Tests.Replay.Model;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Random migrations that the replay accepts and that have SQL for PostgreSQL, one after another, with what a model
/// that follows each object says of the tables after each of them.
/// </summary>
internal sealed class MigrationPath
{
    private const int Attempts = 140;
    private const int Longest = 9;

    private static readonly Regex Required = new(
        @"((?:add|alter|restore) (?:@[a-z_]+(?:\([^)]*\))? )*[a-z]+: )(Int|Long|String);",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    private MigrationPath(
        IReadOnlyList<string> texts,
        IReadOnlyList<IReadOnlyList<PathTable>> tables,
        PreparedDirectory directory
    )
    {
        Texts = texts;
        Tables = tables;
        Directory = directory;
    }

    public IReadOnlyList<string> Texts { get; }

    /// <summary>The tables of the model after each migration.</summary>
    public IReadOnlyList<IReadOnlyList<PathTable>> Tables { get; }

    public PreparedDirectory Directory { get; }

    /// <param name="seed">Which path.</param>
    public static MigrationPath Of(int seed)
    {
        var random = new RandomMigrations(seed);
        var values = new Random(seed);
        var model = new SchemaByIdentity();
        var texts = new List<string>();
        var tables = new List<IReadOnlyList<PathTable>>();
        var directory = default(PreparedDirectory);
        var first = "create module m; create module n;";

        for (var attempt = 0; attempt < Attempts && texts.Count < Longest; attempt++)
        {
            var text = texts.Count == 0 ? first : Filled(random.Migration(model), values);

            // What a 'declare' says is not run by the SQL that the generator writes for it.
            if (text.Contains("declare", StringComparison.Ordinal))
            {
                continue;
            }

            var reading = ReadableDirectory.From(LanguageMigrations.Files([.. texts, text]));

            if (reading.Directory is not { } readable)
            {
                continue;
            }

            var read = PreparedDirectory.Of(readable, PostgreSqlMigrationDatabase.Instance);

            if (read.InFileOrder.Migrations.Any(x => x.Unwritable is not null))
            {
                continue;
            }

            texts.Add(text);
            directory = read;
            model.Apply(readable.Files[^1].File);
            tables.Add(TablesOf(model));
        }

        return new MigrationPath(texts, tables, directory!);
    }

    // Now and then the rows that exist get a value.
    private static string Filled(string text, Random random) =>
        Required.Replace(
            text,
            x =>
                random.Next(2) == 0
                    ? x.Value
                    : $"{x.Groups[1].Value}{x.Groups[2].Value} = "
                        + (x.Groups[2].Value == "String" ? "\"7\";" : "7;")
        );

    private static IReadOnlyList<PathTable> TablesOf(SchemaByIdentity model) =>
        [
            .. model.Entities.Select(entity => new PathTable(
                entity,
                entity.SchemaName,
                entity.TableName,
                entity.Members.ToDictionary(x => (object)x, entity.ColumnOf)
            )),
        ];
}

/// <summary>A table as the model has it: whose it is, where, and the column of each member.</summary>
internal sealed record PathTable(
    object Entity,
    string Schema,
    string Name,
    IReadOnlyDictionary<object, string> Columns
)
{
    public string Quoted => $"\"{Schema}\".\"{Name}\"";
}
