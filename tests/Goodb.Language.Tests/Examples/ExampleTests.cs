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
        var migrations = Read("migrations", "*.goqm").Select(x => x.Text).ToArray();

        var replayed = Replayed.Run(migrations);

        await Assert.That(Replayed.Said(replayed)).IsEqualTo("");
        await Assert
            .That(RepositorySchemaReplayTests.Difference(Folder, replayed.Final.Modules))
            .IsEqualTo("");
    }

    [Test]
    public async Task The_migrations_show_every_kind_of_statement()
    {
        var statements = Read("migrations", "*.goqm")
            .SelectMany(x => MigrationParser.Parse(x.Path, x.Text).Statements)
            .ToList();

        var kinds = statements
            .Select(x => x.GetType().Name)
            .Concat(
                statements
                    .OfType<AlterEntity>()
                    .SelectMany(x => x.Changes)
                    .Select(x => x.GetType().Name)
            )
            .ToHashSet(StringComparer.Ordinal);

        string[] shown =
        [
            "ModuleScope",
            "CreateModule",
            "CreateEntity",
            "RenameEntity",
            "AddMember",
            "KeepMember",
            "DropMember",
            "DropDeclaration",
            "Declare",
            "SqlBlock",
        ];

        await Assert.That(string.Join(",", shown.Where(x => !kinds.Contains(x)))).IsEqualTo("");
    }

    // In the order of their names, which is that of the migrations.
    private static List<(string Path, string Text)> Read(string subfolder, string pattern) =>
        Directory
            .GetFiles(Path.Combine(RepositorySchemas.Root, Folder, subfolder), pattern)
            .Order(StringComparer.Ordinal)
            .Select(x => (x, File.ReadAllText(x)))
            .ToList();
}
