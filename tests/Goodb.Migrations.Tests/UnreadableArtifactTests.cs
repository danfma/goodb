using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>A file of the folder that is no migration is named, with the reason, by whatever reads the folder.</summary>
public sealed class UnreadableArtifactTests
{
    private const string File = "0001_init.json";

    [Test]
    [Arguments("{}", "missing required properties")]
    [Arguments("", "does not contain any JSON")]
    [Arguments("{", "Expected")]
    [Arguments("null", "holds 'null'")]
    [Arguments("[]", "could not be converted")]
    public async Task A_file_that_is_no_migration_is_named_with_the_reason(
        string content,
        string reason
    )
    {
        using var folder = new TempDirectory();
        var path = System.IO.Path.Combine(folder.Path, File);
        System.IO.File.WriteAllText(path, content);

        await Assert
            .That(() => MigrationChain.Load(folder.Path))
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"Cannot read migration file '{path}'")
            .And.HasMessageContaining(reason);
    }

    // Each is a written migration with one thing changed.
    [Test]
    [Arguments("\"SchemaVersion\": 1", "\"SchemaVersion\": 2", "format version 2")]
    [Arguments("\"Name\": \"init\"", "\"Name\": null", "Name")]
    [Arguments("\"Operations\": [", "\"Operations\": [ null,", "null in a list")]
    [Arguments("\"Tables\": [", "\"Tables\": [ null,", "null in a list")]
    [Arguments("\"op\": \"createSchema\"", "\"op\": \"explode\"", "explode")]
    [Arguments("\"op\": \"createSchema\",", "", "discriminator")]
    [Arguments("\"DslType\": \"Int\",", "", "DslType")]
    public async Task A_damaged_migration_is_named_with_the_reason(
        string written,
        string damaged,
        string reason
    )
    {
        using var folder = new TempDirectory();

        var table = new TableSnapshot(
            "app",
            "item",
            [new ColumnSnapshot("id", "Int", true, true, null)],
            []
        );

        var path = MigrationRunner
            .Create(new SchemaSnapshot(1, ["app"], [table]), folder.Path, "init")
            .Path!;

        var json = System.IO.File.ReadAllText(path);
        await Assert.That(json).Contains(written);
        System.IO.File.WriteAllText(path, json.Replace(written, damaged, StringComparison.Ordinal));

        await Assert
            .That(() => MigrationChain.Load(folder.Path))
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"Cannot read migration file '{path}'")
            .And.HasMessageContaining(reason);
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } =
            Directory.CreateTempSubdirectory("goodb_unreadable_").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
