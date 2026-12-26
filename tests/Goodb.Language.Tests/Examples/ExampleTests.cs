using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Language.Tests.Replay;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests.Examples;

// The files of tooling/grammar/examples, which show the language to who writes a grammar or a theme for it.
public sealed class ExampleTests
{
    private const string Folder = "tooling/grammar/examples";

    // 'todo' stands for what a person has yet to decide: a file that has it is refused.
    // A replay makes PlannedData of a data statement; no file writes it.
    private static readonly HashSet<Type> NotShown = [typeof(Todo), typeof(PlannedData)];

    [Test]
    public async Task The_parsers_take_every_schema_and_unit()
    {
        var files = Read("", "*.goql");
        var names = ProjectNames.Resolve(files.Select(x => FileDeclarations.Read(x.Path, x.Text)));
        var schemas = SchemaReader.ReadAll(files, NamingConvention.SnakeCase);

        var units = files
            .Select((x, i) => UnitParser.Parse(x.Path, x.Text, names.Files[i].Module))
            .ToList();

        var problems = schemas
            .SelectMany(x => x.Diagnostics)
            .Concat(units.SelectMany(x => x.Diagnostics))
            .Select(x => $"{x.Location?.FilePath}: {x.Message}");

        await Assert.That(string.Join("\n", problems)).IsEqualTo("");
        await Assert.That(schemas.SelectMany(x => x.Entities).Any()).IsTrue();
        await Assert.That(units.SelectMany(x => x.Queries).Any()).IsTrue();
        await Assert.That(units.SelectMany(x => x.Commands).Any()).IsTrue();
    }

    [Test]
    public async Task The_migrations_give_the_tables_of_the_schema()
    {
        var migrations = Read("migrations", "*.goml").Select(x => x.Text).ToArray();

        var replayed = Replayed.Run(migrations);

        await Assert.That(Replayed.Said(replayed)).IsEqualTo("");

        await Assert.That(SchemaTables.Difference(Folder, replayed.Final.Modules)).IsEqualTo("");
    }

    [Test]
    public async Task The_migrations_show_every_kind_of_statement()
    {
        var statements = Read("migrations", "*.goml")
            .Select(x => MigrationParser.Parse(x.Path, x.Text))
            .ToList();

        var shown = statements
            .SelectMany(x => x.Statements)
            .SelectMany(WithWhatItHolds)
            .Select(x => x.GetType())
            .ToHashSet();

        var kinds = KindsOfTheLanguage().ToList();

        var missing = kinds
            .Where(x => !shown.Contains(x) && !NotShown.Contains(x))
            .Select(x => x.Name);

        await Assert.That(kinds).Contains(typeof(AlterEntity));
        await Assert.That(kinds).Contains(typeof(RemoveTable));
        await Assert.That(string.Join(",", missing)).IsEqualTo("");
        await Assert.That(statements.Any(x => x.WithoutTransaction)).IsTrue();
    }

    // Every kind of statement and of change that the parser of migrations has, so that a new one has to be shown.
    private static IEnumerable<Type> KindsOfTheLanguage() =>
        typeof(ChangeStatement)
            .Assembly.GetTypes()
            .Where(x => !x.IsAbstract)
            .Where(x =>
                x.IsSubclassOf(typeof(ChangeStatement)) || x.IsSubclassOf(typeof(MemberChange))
            );

    // The statement, and what 'alter entity' and 'declare' hold.
    private static IEnumerable<object> WithWhatItHolds(ChangeStatement statement) =>
        statement switch
        {
            AlterEntity altered => [altered, .. altered.Changes],
            Declare declared =>
            [
                declared,
                .. declared.Changes.SelectMany(WithWhatItHolds),
                .. declared.Run.SelectMany(WithWhatItHolds),
            ],
            _ => [statement],
        };

    // In the order of their names, which is that of the migrations.
    private static List<(string Path, string Text)> Read(string subfolder, string pattern) =>
        Directory
            .GetFiles(Path.Combine(RepositorySchemas.Root, Folder, subfolder), pattern)
            .Order(StringComparer.Ordinal)
            .Select(x => (x, File.ReadAllText(x)))
            .ToList();
}
