using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// US1 (T023): schema -> generated partial entity types with properties and links.
public sealed class SchemaEmitTests
{
    private const string TwoEntities = """
        module app

        entity User {
          id: Uuid @primary
          email: String
          bio: String?
          manager: User?
          posts: Set<Post>
          version: Int @concurrency
        }

        entity Post {
          id: Uuid @primary
          title: String
          author: User
        }
        """;

    private static string RunAndConcat(out int sourceCount)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", TwoEntities)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        // Exclude the global, cross-module schema-snapshot file (Feature 014) — this test covers
        // per-entity emission; the snapshot has its own tests (SchemaSnapshotEmitTests).
        var sources = driver
            .GetRunResult()
            .Results[0]
            .GeneratedSources.Where(s => s.HintName != "__GoodbSchemaSnapshot.g.cs")
            .ToArray();
        sourceCount = sources.Length;
        return string.Join("\n", sources.Select(s => s.SourceText.ToString()));
    }

    [Test]
    public async Task Emits_one_partial_per_entity_with_members()
    {
        var generated = RunAndConcat(out var count);

        // Five sources per entity: the partial class, its binding, and the SQL of the binding with that of each database.
        await Assert.That(count).IsEqualTo(10);
        await Assert.That(generated).Contains("public partial class User");
        await Assert.That(generated).Contains("public partial class Post");
        await Assert
            .That(generated)
            .Contains("public required global::System.Guid Id { get; init; }");
        await Assert.That(generated).Contains("public required string Email { get; init; }");
        await Assert.That(generated).Contains("public string? Bio { get; init; }");
        // 086 (Part 2): relationships are schema metadata; entities are flat and hold typed key structs,
        // NOT `<Ref>Id` scalars or runtime navigation wrappers.
        // Optional single ref `manager: User?` → nullable `UserKey? Manager`.
        await Assert.That(generated).Contains("public UserKey? Manager { get; init; }");
        await Assert.That(generated).DoesNotContain("ManagerId { get; init; }");
        // Required single ref `author: User` → required `UserKey Author`.
        await Assert.That(generated).Contains("public required UserKey Author { get; init; }");
        await Assert.That(generated).DoesNotContain("AuthorId { get; init; }");
        // Generated key structs implement IEntityKey<T> with an AOT-clean JsonConverter, and GetAsync takes the key.
        await Assert
            .That(generated)
            .Contains(
                "public readonly record struct UserKey(global::System.Guid Id) : global::Goodb.Abstractions.Entities.IEntityKey<User>"
            );
        await Assert
            .That(generated)
            .Contains(
                "public readonly record struct PostKey(global::System.Guid Id) : global::Goodb.Abstractions.Entities.IEntityKey<Post>"
            );
        await Assert.That(generated).Contains("public static partial class AppKeyExtensions");
        // To-many collection `posts: Set<Post>` → NO entity member (metadata only).
        await Assert.That(generated).DoesNotContain("Posts { get; init; }");
        // No relationship wrappers remain anywhere in the generated output.
        await Assert.That(generated).DoesNotContain("Goodb.Abstractions.Entities.Ref");
        await Assert.That(generated).DoesNotContain(".Unloaded");
        // PK identity equality emitted (FR-051).
        await Assert.That(generated).Contains("public bool Equals(User? other)");
        await Assert.That(generated).Contains(": global::System.IEquatable<User>");
        // Materialization (FR-048): a [SetsRequiredMembers] ctor on the entity partial reading value
        // columns via ordinary setters — no UnsafeAccessor, no backing-field access.
        await Assert
            .That(generated)
            .Contains("[global::System.Diagnostics.CodeAnalysis.SetsRequiredMembers]");
        await Assert
            .That(generated)
            .Contains("internal User(global::Goodb.Abstractions.Querying.IFieldReader reader)");
        await Assert.That(generated).Contains("public User() { }");
        await Assert.That(generated).DoesNotContain("UnsafeAccessor");
        // 002: entities are IMMUTABLE — init-only, no public setters.
        await Assert.That(generated).Contains("public required string Email { get; init; }");
        await Assert.That(generated).DoesNotContain("get; set;");
        // Per-entity binding (002): read + schema metadata only — Materialize, SelectByKey, Schema,
        // CreateTableSql. No INSERT/UPDATE/DELETE/Snapshot/change-tracking (writes are commands).
        await Assert
            .That(generated)
            .Contains(
                "internal sealed class UserBinding : global::Goodb.Abstractions.Entities.IEntityBinding<User>"
            );
        await Assert
            .That(generated)
            .Contains("global::System.Runtime.CompilerServices.ModuleInitializer");
        await Assert
            .That(generated)
            .Contains(
                "public User Materialize(global::Goodb.Abstractions.Querying.IFieldReader reader)"
            );
        await Assert.That(generated).Contains("return new User(reader);");
        await Assert.That(generated).Contains("public string CreateTableSql(");
        await Assert.That(generated).Contains("CREATE TABLE IF NOT EXISTS \"app\".\"user\"");
        await Assert.That(generated).DoesNotContain("INSERT INTO");
        await Assert.That(generated).DoesNotContain("TracksConcurrency");
        await Assert.That(generated).DoesNotContain("Snapshot");
        // FR-020: each single reference adds a `<ref>_id` foreign-key column to CREATE TABLE (typed as the
        // target's PK); collections do NOT get a FK column.
        await Assert.That(generated).Contains("\"author_id\""); // Post.author (required single ref)
        await Assert.That(generated).Contains("\"manager_id\""); // User.manager (optional single ref)
        await Assert.That(generated).DoesNotContain("\"posts_id\""); // Set<Post> collection → no FK column
    }

    [Test]
    public async Task Generation_is_deterministic()
    {
        var first = RunAndConcat(out _);
        var second = RunAndConcat(out _);

        await Assert.That(first).IsEqualTo(second);
    }
}
