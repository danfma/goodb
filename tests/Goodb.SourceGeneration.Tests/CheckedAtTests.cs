using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 097: <c>@checked_at(commit)</c>, its DDL, and what refuses it (ORM684, ORM685).</summary>
public sealed class CheckedAtTests
{
    private const string Clause = "DEFERRABLE INITIALLY DEFERRED";

    [Test]
    public async Task The_foreign_key_is_deferred_on_both_databases_and_no_other_is()
    {
        const string schema = """
            module app

            entity Team { id: Uuid @primary; captain: Player @checked_at(commit) }
            entity Player { id: Uuid @primary; team: Team }
            """;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result)).IsEmpty();

        await Assert
            .That(BindingOf(result, "TeamBinding"))
            .Contains(
                $"FOREIGN KEY (\"captain_id\") REFERENCES \"app\".\"player\" (\"id\") {Clause}"
            )
            .And.Contains(
                $"FOREIGN KEY (\"captain_id\") REFERENCES \"app.player\" (\"id\") {Clause}"
            );

        await Assert.That(BindingOf(result, "PlayerBinding")).DoesNotContain("DEFERRABLE");
    }

    [Test]
    public async Task It_goes_with_a_delete_rule_a_name_and_a_shared_part_in_any_order()
    {
        const string schema = """
            module app

            entity Room { tenant_id: Int; code: Int; rules { primary(tenant_id, code) } }
            entity Lead { id: Int @primary }

            entity Stay {
                id: Int @primary
                tenant_id: Int
                room: Room by (tenant_id shared, code) @checked_at(commit) @when_deleted(delete)
                lead: Lead? @foreign_key(name: "of_lead") @when_deleted(null) @checked_at(commit)
            }
            """;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result)).IsEmpty();

        await Assert
            .That(BindingOf(result, "StayBinding"))
            .Contains($"(\"tenant_id\", \"code\") ON DELETE CASCADE {Clause}")
            .And.Contains(
                $"CONSTRAINT \"of_lead\" FOREIGN KEY (\"lead_id\") REFERENCES \"app\".\"lead\" (\"id\") ON DELETE SET NULL {Clause}"
            );
    }

    [Test]
    public async Task An_heir_has_it_and_the_target_may_be_external()
    {
        const string schema = """
            module app

            external entity Account { id: Int @primary }
            entity Lead { id: Int @primary }
            abstract entity Owned { account: Account @checked_at(commit) }
            trait WithLead { lead: Lead? @checked_at(commit) }
            entity Contract extending Owned, WithLead { id: Int @primary }
            """;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result)).IsEmpty();

        await Assert
            .That(BindingOf(result, "ContractBinding"))
            .Contains($"REFERENCES \"app\".\"account\" (\"id\") {Clause}")
            .And.Contains($"REFERENCES \"app\".\"lead\" (\"id\") {Clause}");
    }

    [Test]
    [Arguments("@checked_at(statement)")]
    [Arguments("@checked_at(\"commit\")")]
    [Arguments("@checked_at()")]
    [Arguments("@checked_at")]
    [Arguments("@checked_at(commit, commit)")]
    [Arguments("@checked_at(time: commit)")]
    [Arguments("@checked_at(Commit)")]
    public async Task Anything_but_commit_is_ORM684(string annotation)
    {
        var errors = ErrorsOf(Run(Referring($"account: Account {annotation}")));

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM684"]);
    }

    [Test]
    public async Task In_an_external_entity_it_is_ORM684()
    {
        const string schema = """
            module app

            entity Account { id: Int @primary }
            external entity Contract { id: Int @primary; account: Account @checked_at(commit) }
            """;

        var errors = ErrorsOf(Run(schema));

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM684"]);
    }

    [Test]
    [Arguments(
        "entity E { id: Int @primary; title: String @checked_at(commit) }",
        "'@checked_at' says when a foreign key is checked, so it only applies to a reference to an entity, not value member 'title'"
    )]
    [Arguments(
        "entity E { id: Int @primary; title: String @unique @checked_at(commit) }",
        "'@checked_at' says when a foreign key is checked, so it only applies to a reference to an entity, not value member 'title'"
    )]
    [Arguments(
        "entity A { id: Int @primary } entity E { id: Int @primary; items: Set<A> @checked_at(commit) }",
        "'@checked_at' is not supported on collection member 'items', which has no column"
    )]
    [Arguments(
        "entity E { id: Int @primary; tags: Set<String> @checked_at(commit) }",
        "'@checked_at' is not supported on collection member 'tags', which takes '@column'"
    )]
    [Arguments(
        "@checked_at(commit) entity E { id: Int @primary }",
        "'@checked_at' is about one member; write it after the type of the member"
    )]
    [Arguments(
        "scalar Code extending String @checked_at(commit)",
        "'@checked_at' means nothing on scalar 'Code'; write it on a reference to an entity"
    )]
    [Arguments(
        "entity E { id: Int @primary; title: String; rules { unique(title) @checked_at(commit) } }",
        "'@checked_at' is about one member; write it after the type of the member"
    )]
    public async Task What_is_no_reference_does_not_take_it(string declaration, string message)
    {
        var refusal = ErrorsOf(Run($"module app\n{declaration}\n")).Single(x => x.Id == "ORM036");

        await Assert.That(refusal.GetMessage(CultureInfo.InvariantCulture)).IsEqualTo(message);
    }

    [Test]
    public async Task Written_twice_it_is_ORM107_and_no_database_has_it_alone()
    {
        var twice = ErrorsOf(
            Run(Referring("account: Account @checked_at(commit) @checked_at(commit)"))
        );

        await Assert.That(twice.Select(x => x.Id)).IsEquivalentTo(["ORM107"]);

        await Assert
            .That(ErrorsOf(Run(Referring("account: Account @postgres::checked_at(commit)"))))
            .IsNotEmpty();
    }

    [Test]
    [Arguments("@checked_at(commit) @when_deleted(restrict)")]
    [Arguments("@when_deleted(restrict) @checked_at(commit)")]
    public async Task With_restrict_it_is_ORM685_at_the_annotation(string annotations)
    {
        var schema = Referring($"account: Account {annotations}");
        var error = ErrorsOf(Run(schema)).Single();

        await Assert.That(error.Id).IsEqualTo("ORM685");

        await Assert
            .That(schema[error.Location.SourceSpan.Start..])
            .StartsWith("@checked_at(commit)")
            .Or.StartsWith("checked_at(commit)");
    }

    [Test]
    public async Task With_restrict_it_is_told_once_where_it_was_written_and_not_in_each_heir()
    {
        const string schema = """
            module app

            entity Account { id: Int @primary }
            abstract entity Owned { account: Account @checked_at(commit) @when_deleted(restrict) }
            entity First extending Owned { id: Int @primary }
            entity Second extending Owned { id: Int @primary }
            """;

        await Assert.That(ErrorsOf(Run(schema)).Select(x => x.Id)).IsEquivalentTo(["ORM685"]);
    }

    private static string Referring(string member) =>
        $$"""
            module app

            entity Account { id: Int @primary }
            entity Contract { id: Int @primary; {{member}} }
            """;

    private static GeneratorDriverRunResult Run(
        string schema,
        string? database = null,
        string? second = null
    )
    {
        var compilation = CSharpCompilation.Create(
            assemblyName: "CheckedAtTestApp",
            syntaxTrees:
            [
                CSharpSyntaxTree.ParseText("namespace CheckedAtTestApp; public class Host {}"),
            ],
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (database is not null)
        {
            options["build_property.GoodbDatabase"] = database;
        }

        var driver = CSharpGeneratorDriver.Create(
            generators: [new GoodbGenerator().AsSourceGenerator()],
            additionalTexts:
            [
                new TestAdditionalText("/app/schema.goql", schema),
                .. second is null
                    ? Array.Empty<TestAdditionalText>()
                    : [new TestAdditionalText("/app/second.goql", second)],
            ],
            optionsProvider: new TestOptionsProvider(options)
        );

        return driver.RunGenerators(compilation).GetRunResult();
    }

    private static IReadOnlyList<Diagnostic> ErrorsOf(GeneratorDriverRunResult result) =>
        [.. result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)];

    private static string BindingOf(GeneratorDriverRunResult result, string className) =>
        result
            .GeneratedTrees.Select(x => x.ToString())
            .Single(x => x.Contains($"class {className}"));

    private sealed class TestOptionsProvider(IReadOnlyDictionary<string, string> global)
        : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _global = new Map(global);

        public override AnalyzerConfigOptions GlobalOptions => _global;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Map.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Map.Empty;

        private sealed class Map(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public static readonly Map Empty = new(new Dictionary<string, string>());

            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
                values.TryGetValue(key, out value);
        }
    }
}
