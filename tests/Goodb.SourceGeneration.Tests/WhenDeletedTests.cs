using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 084: @when_deleted(delete | null) parsing, validation (ORM595-ORM597), inheritance, external targets, and DDL.
public sealed class WhenDeletedTests
{
    [Test]
    public async Task Emits_ON_DELETE_CASCADE_and_ON_DELETE_SET_NULL_on_both_dialects_and_leaves_default_unchanged()
    {
        const string withoutRule = """
            module app;

            entity Account { id: Int @primary; }
            entity Lead { id: Int @primary; }

            entity Contract {
                id: Int @primary;
                account: Account;
                lead: Lead?;
            }
            """;

        const string withRules = """
            module app;

            entity Account { id: Int @primary; }
            entity Lead { id: Int @primary; }

            entity Contract {
                id: Int @primary;
                account: Account @when_deleted(delete);
                lead: Lead? @when_deleted(null);
            }
            """;

        var baseline = Run(withoutRule);
        var updated = Run(withRules);

        await Assert.That(ErrorsOf(baseline)).IsEmpty();
        await Assert.That(ErrorsOf(updated)).IsEmpty();

        var baselineContract = BindingOf(baseline, "ContractBinding");
        var updatedContract = BindingOf(updated, "ContractBinding");

        await Assert.That(baselineContract).DoesNotContain("ON DELETE");

        await Assert
            .That(updatedContract)
            .Contains(
                "CONSTRAINT \"contract_account_id_fkey\" FOREIGN KEY (\"account_id\") "
                    + "REFERENCES \"app\".\"account\" (\"id\") ON DELETE CASCADE"
            );

        await Assert
            .That(updatedContract)
            .Contains(
                "CONSTRAINT \"contract_lead_id_fkey\" FOREIGN KEY (\"lead_id\") "
                    + "REFERENCES \"app\".\"lead\" (\"id\") ON DELETE SET NULL"
            );

        await Assert
            .That(updatedContract)
            .Contains(
                "CONSTRAINT \"contract_account_id_fkey\" FOREIGN KEY (\"account_id\") "
                    + "REFERENCES \"app.account\" (\"id\") ON DELETE CASCADE"
            );

        await Assert
            .That(updatedContract)
            .Contains(
                "CONSTRAINT \"contract_lead_id_fkey\" FOREIGN KEY (\"lead_id\") "
                    + "REFERENCES \"app.lead\" (\"id\") ON DELETE SET NULL"
            );
    }

    [Test]
    public async Task Allowed_in_abstract_entity_and_trait_and_targeting_external_entity()
    {
        const string schema = """
            module app;

            external entity ExternalAccount { id: Int @primary; }
            entity Lead { id: Int @primary; }

            abstract entity Owned {
                account: ExternalAccount @when_deleted(delete);
            }

            trait WithLead {
                lead: Lead? @when_deleted(null);
            }

            entity Contract extending Owned, WithLead {
                id: Int @primary;
            }
            """;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result)).IsEmpty();

        var binding = BindingOf(result, "ContractBinding");

        await Assert
            .That(binding)
            .Contains("REFERENCES \"app\".\"external_account\" (\"id\") ON DELETE CASCADE");

        await Assert
            .That(binding)
            .Contains("REFERENCES \"app\".\"lead\" (\"id\") ON DELETE SET NULL");
    }

    [Test]
    public async Task Shared_part_delete_is_allowed_on_both_databases()
    {
        const string schema = """
            module app;

            entity Account {
                id: Int @primary;
                tenant_id: Int;

                rules {
                  unique(tenant_id, id);
                }
            }

            entity Contract {
                id: Int @primary;
                tenant_id: Int;
                account: Account by (tenant_id shared, id) @when_deleted(delete);
            }
            """;

        var result = Run(schema);

        await Assert.That(ErrorsOf(result)).IsEmpty();

        var binding = BindingOf(result, "ContractBinding");

        await Assert
            .That(binding)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"account_id\") REFERENCES \"app\".\"account\" (\"tenant_id\", \"id\") ON DELETE CASCADE"
            );

        await Assert
            .That(binding)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"account_id\") REFERENCES \"app.account\" (\"tenant_id\", \"id\") ON DELETE CASCADE"
            );
    }

    [Test]
    public async Task Shared_part_null_is_ORM597_unless_PostgreSql_alone_and_emits_column_list_on_PostgreSql_alone()
    {
        const string schema = """
            module app;

            entity Lead {
                id: Int @primary;
                tenant_id: Int;

                rules {
                  unique(tenant_id, id);
                }
            }

            entity Contract {
                id: Int;
                tenant_id: Int;
                lead: Lead? by (tenant_id shared, id) @when_deleted(null);

                rules {
                  primary(tenant_id, id);
                }
            }
            """;

        var both = Run(schema);

        await Assert.That(ErrorsOf(both).Select(x => x.Id)).IsEquivalentTo(["ORM597"]);

        var pgOnly = Run(schema, database: "PostgreSql");

        await Assert.That(ErrorsOf(pgOnly)).IsEmpty();

        var binding = BindingOf(pgOnly, "ContractBinding");

        await Assert
            .That(binding)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"lead_id\") REFERENCES \"app\".\"lead\" (\"tenant_id\", \"id\") ON DELETE SET NULL (\"lead_id\")"
            );
    }

    // ORM597 asks for a setting that does not help where ORM596 refuses the reference (#71).
    [Test]
    [Arguments(
        "entity Contract { id: Int @primary; tenant_id: Int; lead: Lead by (tenant_id shared, id) @when_deleted(null); }"
    )]
    [Arguments(
        "entity Contract { id: Int; tenant_id: Int; lead: Lead? by (tenant_id shared, id) @when_deleted(null); rules { primary(tenant_id, id, lead); } }"
    )]
    [Arguments(
        "abstract entity Signed { tenant_id: Int; lead: Lead by (tenant_id shared, id) @when_deleted(null); } entity Contract extending Signed { id: Int @primary; }"
    )]
    [Arguments(
        "abstract entity Signed { tenant_id: Int; lead: Lead? by (tenant_id shared, id) @when_deleted(null); } entity Contract extending Signed { id: Int; rules { primary(tenant_id, id, lead); } }"
    )]
    public async Task Shared_part_null_that_ORM596_refuses_is_not_ORM597_too(string declarations)
    {
        var schema = $$"""
            module app;

            entity Lead { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }

            {{declarations}}
            """;

        var errors = ErrorsOf(Run(schema)).Select(x => x.Id).ToList();

        await Assert.That(errors).Contains("ORM596");
        await Assert.That(errors).DoesNotContain("ORM597");
    }

    [Test]
    public async Task Shared_part_null_of_an_optional_reference_is_ORM597_alone()
    {
        const string schema = """
            module app;

            entity Lead { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }

            entity Contract { id: Int @primary; tenant_id: Int; lead: Lead? by (tenant_id shared, id) @when_deleted(null); }
            """;

        var errors = ErrorsOf(Run(schema)).Select(x => x.Id);

        await Assert.That(errors).IsEquivalentTo(["ORM597"]);
    }

    // What an abstract entity of one file declares may be refused only by what extends it in another (#71).
    [Test]
    [Arguments(
        "?",
        "entity Contract extending Signed { id: Int; rules { primary(tenant_id, id, lead); } }"
    )]
    [Arguments("", "entity Contract extending Signed { id: Int @primary; }")]
    public async Task Shared_part_null_refused_across_files_is_not_ORM597_too(
        string optional,
        string heir
    )
    {
        var declared = $$"""
            module app;

            entity Lead { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }

            abstract entity Signed { tenant_id: Int; lead: Lead{{optional}} by (tenant_id shared, id) @when_deleted(null); }
            """;

        var errors = ErrorsOf(Run(declared, second: "module app;\n" + heir))
            .Select(x => x.Id)
            .ToList();

        await Assert.That(errors).Contains("ORM596");
        await Assert.That(errors).DoesNotContain("ORM597");
    }

    [Test]
    public async Task Shared_part_null_inherited_across_files_is_ORM597()
    {
        const string declared = """
            module app;

            entity Lead { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }

            abstract entity Signed { tenant_id: Int; lead: Lead? by (tenant_id shared, id) @when_deleted(null); }
            """;

        var result = Run(
            declared,
            second: "module app;\nentity Contract extending Signed { id: Int @primary; }"
        );

        await Assert.That(ErrorsOf(result).Select(x => x.Id)).IsEquivalentTo(["ORM597"]);
    }

    // The setting does help the one that nothing else refuses, so it is told.
    [Test]
    public async Task Shared_part_null_of_an_heir_that_ORM596_does_not_refuse_is_ORM597()
    {
        const string schema = """
            module app;

            entity Lead { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }

            abstract entity Signed { tenant_id: Int; lead: Lead? by (tenant_id shared, id) @when_deleted(null); }
            entity Keyed extending Signed { id: Int; rules { primary(tenant_id, id, lead); } }
            entity Plain extending Signed { id: Int @primary; }
            """;

        var errors = ErrorsOf(Run(schema)).Select(x => x.Id).ToList();

        await Assert.That(errors).Contains("ORM596");
        await Assert.That(errors.Where(x => x == "ORM597")).HasSingleItem();
    }

    [Test]
    public async Task Shared_part_null_over_composite_target_lists_all_own_columns()
    {
        const string schema = """
            module app;

            entity Slot {
                tenant_id: Int;
                region: Int;
                seq: Int;

                rules {
                  primary(tenant_id, region, seq);
                }
            }

            entity Contract {
                id: Int @primary;
                tenant_id: Int;
                slot: Slot? by (tenant_id shared, region, seq) @when_deleted(null);
            }
            """;

        var result = Run(schema, database: "PostgreSql");

        await Assert.That(ErrorsOf(result)).IsEmpty();

        var binding = BindingOf(result, "ContractBinding");

        await Assert.That(binding).Contains("ON DELETE SET NULL (\"slot_region\", \"slot_seq\")");
    }

    [Test]
    [Arguments("@when_deleted(cascade)")]
    [Arguments("@when_deleted(set_null)")]
    [Arguments("@when_deleted(no_action)")]
    [Arguments("@when_deleted(\"delete\")")]
    [Arguments("@when_deleted()")]
    [Arguments("@when_deleted")]
    [Arguments("@when_deleted(delete, null)")]
    [Arguments("@when_deleted(rule: delete)")]
    public async Task Invalid_when_deleted_argument_is_ORM595(string annotation)
    {
        var schema = $$"""
            module app;

            entity Account { id: Int @primary; }

            entity Contract {
                id: Int @primary;
                account: Account {{annotation}};
            }
            """;

        var errors = ErrorsOf(Run(schema));

        await Assert.That(errors.Select(x => x.Id)).Contains("ORM595");
    }

    [Test]
    public async Task When_deleted_inside_external_entity_is_ORM595()
    {
        const string schema = """
            module app;

            entity Account { id: Int @primary; }

            external entity ExternalContract {
                id: Int @primary;
                account: Account @when_deleted(delete);
            }
            """;

        var errors = ErrorsOf(Run(schema));

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM595"]);
    }

    [Test]
    [Arguments("entity E { id: Int @primary; title: String @when_deleted(delete); }")]
    [Arguments(
        "entity A { id: Int @primary; } entity E { id: Int @primary; items: Set<A> @when_deleted(delete); }"
    )]
    [Arguments("entity E { id: Int @primary; tags: Set<String> @when_deleted(delete); }")]
    [Arguments("@when_deleted(delete) entity E { id: Int @primary; }")]
    [Arguments("scalar Code extending String @when_deleted(delete);")]
    public async Task When_deleted_on_non_reference_is_refused(string declaration)
    {
        var schema = $"module app;\n{declaration}\n";
        var errors = ErrorsOf(Run(schema));

        await Assert.That(errors).IsNotEmpty();
    }

    [Test]
    public async Task Database_prefix_and_repeated_when_deleted_are_refused()
    {
        const string prefixed = """
            module app;

            entity Account { id: Int @primary; }
            entity Contract { id: Int @primary; account: Account @postgres::when_deleted(delete); }
            """;

        const string repeated = """
            module app;

            entity Account { id: Int @primary; }
            entity Contract { id: Int @primary; account: Account @when_deleted(delete) @when_deleted(null); }
            """;

        await Assert.That(ErrorsOf(Run(prefixed))).IsNotEmpty();
        await Assert.That(ErrorsOf(Run(repeated)).Select(x => x.Id)).Contains("ORM107");
    }

    [Test]
    public async Task Null_on_required_reference_is_ORM596_including_in_abstract_entity_and_trait()
    {
        const string direct = """
            module app;

            entity Lead { id: Int @primary; }
            entity Contract { id: Int @primary; lead: Lead @when_deleted(null); }
            """;

        const string viaAbstract = """
            module app;

            entity Lead { id: Int @primary; }
            abstract entity Base { lead: Lead @when_deleted(null); }
            entity Contract extending Base { id: Int @primary; }
            """;

        const string viaTrait = """
            module app;

            entity Lead { id: Int @primary; }
            trait WithLead { lead: Lead @when_deleted(null); }
            entity Contract extending WithLead { id: Int @primary; }
            """;

        await Assert.That(ErrorsOf(Run(direct)).Select(x => x.Id)).IsEquivalentTo(["ORM596"]);
        await Assert.That(ErrorsOf(Run(viaAbstract)).Select(x => x.Id)).IsEquivalentTo(["ORM596"]);
        await Assert.That(ErrorsOf(Run(viaTrait)).Select(x => x.Id)).IsEquivalentTo(["ORM596"]);
    }

    [Test]
    public async Task Null_on_reference_with_own_column_in_primary_key_is_ORM596()
    {
        const string schema = """
            module app;

            entity Lead { id: Int @primary; }

            entity Contract {
                id: Int;
                lead: Lead? @when_deleted(null);

                rules {
                  primary(id, lead);
                }
            }
            """;

        var errors = ErrorsOf(Run(schema));

        await Assert.That(errors.Select(x => x.Id)).Contains("ORM596");
    }

    [Test]
    public async Task Shared_null_in_abstract_entity_whose_shared_member_is_on_concrete_reports_ORM597_once_with_own_column()
    {
        const string schema = """
            module app;

            entity Lead {
                tenant_id: Uuid;
                id: Int;

                rules {
                  primary(tenant_id, id);
                }
            }

            abstract entity ScopedContract {
                lead: Lead? by (tenant_id shared, id) @when_deleted(null);
            }

            entity Contract extending ScopedContract {
                tenant_id: Uuid;
                id: Int;

                rules {
                  primary(tenant_id, id);
                }
            }
            """;

        var errors = ErrorsOf(Run(schema));

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM597"]);

        var message = errors[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("ON DELETE SET NULL (lead_id)");
        await Assert.That(message).DoesNotContain("lead_tenant_id");
    }

    private static GeneratorDriverRunResult Run(
        string schema,
        string? database = null,
        string? second = null
    )
    {
        var compilation = CSharpCompilation.Create(
            assemblyName: "WhenDeletedTestApp",
            syntaxTrees:
            [
                CSharpSyntaxTree.ParseText("namespace WhenDeletedTestApp; public class Host {}"),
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
