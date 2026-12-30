using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 082: force: true on @postgres::policy, validation (ORM583), inheritance, collection tables, and DDL emission.
public sealed class ForcePolicyEmitTests
{
    private const string Header = """
        module app

        session tenant_id: Uuid
        session clearance: Int
        """;

    [Test]
    public async Task Forced_policy_emits_FORCE_ROW_LEVEL_SECURITY_and_unforced_does_not()
    {
        const string schema = """
            module app

            session tenant_id: Uuid

            entity ForcedVenue {
                id: Uuid @primary
                tenant_id: Uuid @default(session::tenant_id)

                rules {
                  postgres::policy(tenant_id == session::tenant_id, force: true)
                }
            }

            entity PlainVenue {
                id: Uuid @primary
                tenant_id: Uuid @default(session::tenant_id)

                rules {
                  postgres::policy(tenant_id == session::tenant_id)
                }
            }
            """;

        var result = Run(schema);

        await Assert
            .That(result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error))
            .IsEmpty();

        var trees = result.GeneratedTrees.Select(x => x.ToString()).ToList();
        var forced = trees.Single(x => x.Contains("class ForcedVenueBinding"));
        var plain = trees.Single(x => x.Contains("class PlainVenueBinding"));

        await Assert
            .That(forced)
            .Contains(
                "ALTER TABLE \"app\".\"forced_venue\" ENABLE ROW LEVEL SECURITY; "
                    + "ALTER TABLE \"app\".\"forced_venue\" FORCE ROW LEVEL SECURITY; "
                    + "CREATE POLICY \"forced_venue_policy\""
            );

        await Assert.That(plain).DoesNotContain("FORCE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task Inheritance_from_abstract_entity_and_trait_forces_child_and_collection_table()
    {
        const string schema = """
            module app

            session tenant_id: Uuid
            session clearance: Int

            abstract entity Owned {
                tenant_id: Uuid @default(session::tenant_id)

                rules {
                  postgres::policy(tenant_id == session::tenant_id, force: true)
                }
            }

            entity Venue extending Owned {
                id: Int @primary
                level: Int
                tags: Set<String>(table: "venue_tags")

                rules {
                  postgres::policy(level <= session::clearance)
                }
            }

            trait ForcedTrait {
                tenant_id: Uuid @default(session::tenant_id)

                rules {
                  postgres::policy(tenant_id == session::tenant_id, force: true)
                }
            }

            entity Room extending ForcedTrait {
                id: Int @primary
            }
            """;

        var result = Run(schema);

        await Assert
            .That(result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error))
            .IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY")
            .And.Contains("ALTER TABLE \"app\".\"venue_tags\" FORCE ROW LEVEL SECURITY")
            .And.Contains("ALTER TABLE \"app\".\"room\" FORCE ROW LEVEL SECURITY");
    }

    [Test]
    [Arguments("policy(tenant_id == session::tenant_id, force: true);")]
    [Arguments("postgres::policy(true, to: \"dispatcher\", force: true);")]
    [Arguments("postgres::policy(true, to: \"janitor\", for: \"select\", force: true);")]
    [Arguments("postgres::policy(tenant_id == session::tenant_id, force: false);")]
    [Arguments("postgres::policy(tenant_id == session::tenant_id, force: \"true\");")]
    [Arguments("postgres::policy(tenant_id == session::tenant_id, force: 1);")]
    [Arguments("postgres::policy(tenant_id == session::tenant_id, force: (true));")]
    public async Task Invalid_force_reports_ORM583(string rule)
    {
        var schema = $$"""
            {{Header}}

            entity Venue {
                id: Int @primary;
                tenant_id: Uuid @default(session::tenant_id);

                rules {
                  {{rule}}
                }
            }
            """;

        var diagnostics = Run(schema).Diagnostics;

        await Assert
            .That(diagnostics.Select(x => x.Id))
            .Contains("ORM583")
            .And.DoesNotContain("ORM105");
    }

    [Test]
    public async Task Child_cannot_take_force_off_with_force_false()
    {
        const string schema = """
            module app

            session tenant_id: Uuid
            session clearance: Int

            abstract entity Owned {
                tenant_id: Uuid @default(session::tenant_id)

                rules {
                  postgres::policy(tenant_id == session::tenant_id, force: true)
                }
            }

            entity Venue extending Owned {
                id: Int @primary
                level: Int

                rules {
                  postgres::policy(level <= session::clearance, force: false)
                }
            }
            """;

        var diagnostics = Run(schema).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).Contains("ORM583");
    }

    [Test]
    public async Task External_entity_with_forced_policy_is_refused_as_ORM433()
    {
        const string schema = """
            module app

            session tenant_id: Uuid

            external entity Venue {
                id: Int @primary
                tenant_id: Uuid

                rules {
                  postgres::policy(tenant_id == session::tenant_id, force: true)
                }
            }
            """;

        var diagnostics = Run(schema).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).Contains("ORM433");
    }

    [Test]
    public async Task Forced_general_policy_allows_to_and_for_role_policies_beside_it()
    {
        const string schema = """
            module app

            session tenant_id: Uuid

            entity Venue {
                id: Int @primary
                tenant_id: Uuid @default(session::tenant_id)

                rules {
                  postgres::policy(tenant_id == session::tenant_id, force: true)
                  postgres::policy(true, to: "janitor", for: "select", name: "janitor_read")
                }
            }
            """;

        var result = Run(schema);

        await Assert
            .That(result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error))
            .IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains("ALTER TABLE \"app\".\"venue\" FORCE ROW LEVEL SECURITY")
            .And.Contains(
                "CREATE POLICY \"janitor_read\" ON \"app\".\"venue\" FOR SELECT TO \"janitor\""
            );
    }

    private static GeneratorDriverRunResult Run(string schema) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", schema))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
