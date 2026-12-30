using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 041: what a policy may not say, on each declaration that takes one.
public sealed class PolicyWaysInTests
{
    private const string Module =
        "module school\n"
        + "session tenant_id: Uuid\n"
        + "function owner_of(id: Int): Uuid = \"owner_of\"\n";

    private static Diagnostic[] Diagnostics(string policy, string declaration) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText("schema/school.goql", Module + Declared(policy, declaration))
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Results.SelectMany(x => x.Diagnostics)
            .ToArray();

    private static string Declared(string policy, string declaration) =>
        declaration switch
        {
            "entity" => $$"""
                entity E {
                  id: Int @primary;
                  tenant_id: Uuid;

                  rules {
                    {{policy}}
                  }
                }
                """,
            "trait" => $$"""
                trait Owned {
                  tenant_id: Uuid;

                  rules {
                    {{policy}}
                  }
                }

                entity E extending Owned {
                  id: Int @primary;
                }
                """,
            "abstract entity" => $$"""
                abstract entity Owned {
                  tenant_id: Uuid;

                  rules {
                    {{policy}}
                  }
                }

                entity E extending Owned {
                  id: Int @primary;
                }
                """,
            _ => $$"""
                trait Unused {
                  tenant_id: Uuid;

                  rules {
                    {{policy}}
                  }
                }

                entity E {
                  id: Int @primary;
                  tenant_id: Uuid;
                }
                """,
        };

    [Test]
    [Arguments("entity")]
    [Arguments("trait")]
    [Arguments("abstract entity")]
    [Arguments("unused trait")]
    public async Task A_policy_of_SQLite_is_refused(string declaration)
    {
        var diagnostics = Diagnostics(
            "sqlite::policy(tenant_id == session::tenant_id);",
            declaration
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM358"]);

        await Assert
            .That(diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .Contains("'@sqlite::policy' is refused");
    }

    [Test]
    [Arguments("entity", "tenant_id == owner_of(id) || tenant_id == session::tenant_id")]
    [Arguments("trait", "tenant_id == owner_of(1) || tenant_id == session::tenant_id")]
    [Arguments("abstract entity", "tenant_id == owner_of(1) || tenant_id == session::tenant_id")]
    [Arguments("entity", "tenant_id == school::owner_of(id) && tenant_id == session::tenant_id")]
    [Arguments("trait", "school::owner_of(1) == session::tenant_id")]
    [Arguments("entity", "session::tenant_id == school::owner_of(id)")]
    [Arguments("entity", "owner_of(id) is null && tenant_id == session::tenant_id")]
    [Arguments("entity", "tenant_id == (owner_of(id) ?? session::tenant_id)")]
    [Arguments("entity", "!(tenant_id != owner_of(id)) && tenant_id == session::tenant_id")]
    public async Task A_call_of_a_function_in_a_policy_is_refused(
        string declaration,
        string condition
    )
    {
        var diagnostics = Diagnostics($"postgres::policy({condition});", declaration);
        var refusal = diagnostics.FirstOrDefault(x => x.Id == "ORM374");

        await Assert.That(diagnostics.Select(x => x.Id)).DoesNotContain("ORM105");

        await Assert
            .That(refusal?.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .Contains("not called in 'policy'");
    }
}
