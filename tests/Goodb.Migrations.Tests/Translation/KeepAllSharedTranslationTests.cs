using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Files;
using Goodb.Migrations.Tests.Authoring;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// Feature 086: a reference that shares every part of its key has no column of its own, so that keeping its entity
/// leaves none for it, and only its foreign key goes.
/// </summary>
public sealed class KeepAllSharedTranslationTests
{
    private const string Initial = """
        create module app;
        create entity Room { id: Int @primary; tenant: Int; number: Int; rules { unique(tenant, number); } }
        create entity Stay { id: Int @primary; tenant: Int; number: Int; room: Room by (tenant shared, number shared); }
        """;

    private const string Keep = "module app;\nkeep entity Stay;";

    [Test]
    public async Task Keeping_the_entity_drops_the_foreign_key_and_no_column()
    {
        var migration = PrepareLast(PostgreSqlMigrationDatabase.Instance, Initial, Keep);

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsEmpty();
        await Assert.That(migration.Unwritable).IsNull();
        await Assert.That(sql).Contains("DROP CONSTRAINT");
        await Assert.That(sql).DoesNotContain("DROP COLUMN");
    }

    [Test]
    public async Task Restoring_the_entity_brings_the_foreign_key_back()
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            Initial,
            Keep,
            "module app;\nrestore entity Stay;"
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Unwritable).IsNull();
        await Assert.That(sql).Contains("REFERENCES \"app\".\"room\"");
        await Assert.That(sql).DoesNotContain("ADD COLUMN");
    }

    [Test]
    public async Task Sqlite_keeps_and_restores_it()
    {
        var prepared = PrepareDirectory(
            SqliteMigrationDatabase.Instance,
            Initial,
            Keep,
            "module app;\nrestore entity Stay;"
        );

        foreach (var migration in prepared.InFileOrder.Migrations)
        {
            await Assert.That(migration.Drops).IsEmpty();
            await Assert.That(migration.Unwritable).IsNull();
        }
    }

    // The reference holds no column that would say what it referred to.
    [Test]
    [Arguments("drop entity Room;")]
    [Arguments("keep entity Room;")]
    public async Task It_does_not_come_back_to_a_target_that_is_gone(string change)
    {
        var reading = ReadDirectory(
            Initial,
            Keep,
            $"module app;\n{change}",
            "module app;\nrestore entity Stay;"
        );

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsNotEmpty();
    }

    [Test]
    public async Task It_comes_back_without_the_reference_to_a_dropped_target()
    {
        var reading = ReadDirectory(
            Initial,
            Keep,
            "module app;\ndrop entity Room;",
            "module app;\nalter entity Stay { drop room; }\nrestore entity Stay;"
        );

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsEmpty();
    }

    // The entity keeps its columns and what is over them, whatever the parts are and however they are written.
    [Test]
    [Arguments(
        "create entity Room { id: Int @primary; tenant: Int; number: Int; rules { unique(number, tenant); } } "
            + "create entity Stay { id: Int @primary; tenant: Int; number: Int; room: Room by (tenant shared, number shared); "
            + "rules { index(room, id); unique(room, id); } }"
    )]
    [Arguments(
        "create entity Tenant { id: Int @primary; } "
            + "create entity Room { id: Int @primary; tenant: Tenant; number: Int; rules { unique(tenant, number); } } "
            + "create entity Stay { id: Int @primary; tenant: Tenant; number: Int; room: Room by (tenant shared, number shared); "
            + "rules { index(room, id); unique(room, id); } }"
    )]
    [Arguments(
        "create entity Tenant { id: Int @primary; } "
            + "create entity Room { id: Int @primary; tenant: Tenant; number: Int; rules { unique(tenant, number); } } "
            + "create entity Stay { id: Int @primary; tenant_id: Int; number: Int; "
            + "room: Room by (tenant.id shared with tenant_id, number shared); }"
    )]
    public async Task Keeping_the_entity_changes_no_column_index_or_unique(string created)
    {
        var migration = PrepareLast(
            PostgreSqlMigrationDatabase.Instance,
            "create module app; " + created,
            Keep
        );

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsEmpty();
        await Assert.That(sql).Contains("DROP CONSTRAINT");
        await Assert.That(sql).DoesNotContain("ADD ");
        await Assert.That(sql).DoesNotContain("CREATE ");
        await Assert.That(sql).DoesNotContain("DROP INDEX");
        await Assert.That(sql).DoesNotContain("_key\"");
    }

    // A new entity of the name is not the one that was referred to.
    [Test]
    public async Task It_does_not_come_back_to_a_new_entity_with_the_name_of_its_target()
    {
        var reading = ReadDirectory(
            Initial,
            Keep,
            "module app;\ndrop entity Room;",
            "module app;\ncreate entity Room { id: Int @primary; tenant: Int; number: Int; }",
            "module app;\nrestore entity Stay;"
        );

        await Assert.That(reading.Diagnostics.Where(x => x.IsError)).IsNotEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("entity Stay { id: Int @primary; tenant: Int; number: Int; }")]
    public async Task Create_and_status_read_a_kept_entity_whose_target_was_dropped(string schema)
    {
        var texts = new[] { Initial, Keep + "\ndrop entity Room;" };
        var sources = Schemas.Sources("module app;\n" + schema);

        var proposal = MigrationProposal.Of(
            Files(texts),
            new MigrationRequest(sources, "next") { Target = TargetDatabase.PostgreSql }
        );

        await Assert.That(proposal.Diagnostics.Where(x => x.IsError)).IsEmpty();
    }

    private static PreparedMigration PrepareLast(
        IMigrationDatabase database,
        params string[] texts
    ) => PrepareDirectory(database, texts).InFileOrder.Migrations[^1];

    private static PreparedDirectory PrepareDirectory(
        IMigrationDatabase database,
        params string[] texts
    )
    {
        var reading = ReadDirectory(texts);

        if (reading.Directory is null)
        {
            throw new InvalidOperationException(
                string.Join("\n", reading.Diagnostics.Select(x => x.Message))
            );
        }

        return PreparedDirectory.Of(reading.Directory, database);
    }

    private static DirectoryReading ReadDirectory(params string[] texts) =>
        ReadableDirectory.From(Files(texts));

    private static List<MigrationDirectoryFile> Files(params string[] texts)
    {
        var lines = texts.Select(
            (text, index) => $"m{index + 1} {MigrationHash.Of(text).Value} 1\n"
        );

        return texts
            .Select(
                (text, index) =>
                    new MigrationDirectoryFile($"migrations/{index + 1:D4}_m{index + 1}.goml", text)
            )
            .Append(
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
                )
            )
            .ToList();
    }
}
