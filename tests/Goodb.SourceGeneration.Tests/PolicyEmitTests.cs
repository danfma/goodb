using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 041: what is generated for session values and policies.
public sealed class PolicyEmitTests
{
    private const string Schema = """
        module school;

        session tenant_id: Uuid;
        session actor: String @setting("app.actor");

        @postgres::policy(tenant_id == session::tenant_id)
        trait TenantOwned {
            tenant_id: Uuid @default(session::tenant_id);
        }

        entity Student extending TenantOwned {
            id: Uuid @primary;
            name: String;
            author: String @default(session::actor);
        }

        entity Note {
            id: Uuid @primary;
            text: String;
        }

        query students() {
            from s in Student
            select s
        }

        query notes() {
            from n in Note
            select n
        }

        query of_tenant() {
            from n in Note
            where n.id == session::tenant_id
            select n
        }

        query noted_students() {
            from n in Note
            where (from s in Student where s.id == n.id select s).Any()
            select n
        }

        mutation enroll(id: Uuid, name: String) {
            insert Student s {
                s.id = id,
                s.name = name
            }
        }

        mutation rename(id: Uuid, name: String) {
            update Student s
            where s.id == id
            set { s.name = name }
        }
        """;

    private static string Generated(string file)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/school.goql", Schema)
        );

        var result = driver.RunGenerators(CSharpCompilation.Create("Tests")).GetRunResult();

        var errors = result.Results.SelectMany(x => x.Diagnostics).Select(x => x.ToString());

        return result
                .Results.SelectMany(x => x.GeneratedSources)
                .Where(x => x.HintName.Contains(file))
                .Select(x => x.SourceText.ToString())
                .FirstOrDefault()
            ?? string.Join("\n", errors);
    }

    private static string Method(string source, string name)
    {
        var start = source.IndexOf(" " + name + "(", System.StringComparison.Ordinal);
        var end = source.IndexOf("\n        public ", start + 1, System.StringComparison.Ordinal);

        return end < 0 ? source[start..] : source[start..end];
    }

    [Test]
    public async Task The_snapshot_marks_the_table_that_reads_the_session()
    {
        var snapshot = Generated("Snapshot");

        await Assert.That(snapshot).Contains("Entity = \"school.Student\", ReadsSession = true");
        await Assert.That(snapshot.Split("ReadsSession").Length).IsEqualTo(2);
    }

    [Test]
    public async Task The_generated_code_compiles()
    {
        var errors = GeneratedCodeCompilation.Errors(Schema, "internal static class User;");

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task A_unit_over_a_policed_table_asks_the_session_first()
    {
        var method = Method(Generated("Queries"), "Students");

        await Assert.That(method).Contains("__session.RequirePolicies(");
        await Assert.That(method).Contains("PolicedTables = [");
    }

    [Test]
    public async Task A_policed_table_reached_by_a_subquery_is_asked_for()
    {
        await Assert
            .That(Method(Generated("Queries"), "NotedStudents"))
            .Contains("__session.RequirePolicies(");
    }

    [Test]
    public async Task A_unit_over_a_table_without_policy_asks_for_nothing()
    {
        await Assert.That(Method(Generated("Queries"), "Notes")).DoesNotContain("Require");
    }

    [Test]
    public async Task A_session_value_of_a_unit_is_read_before_the_statement_and_bound()
    {
        var method = Method(Generated("Queries"), "OfTenant");

        await Assert.That(method).Contains(".SessionValues<global::");
        await Assert.That(method).Contains("__schoolSessionValues.TenantId");
    }

    [Test]
    public async Task An_insert_binds_the_session_values_that_it_leaves_out()
    {
        var method = Method(Generated("Commands"), "Enroll");

        await Assert.That(method).Contains("__schoolSessionValues.TenantId");
        await Assert.That(method).Contains("__schoolSessionValues.Actor");
    }

    [Test]
    public async Task The_table_gets_a_policy_on_PostgreSql()
    {
        var binding = Generated("Student.Binding");

        await Assert.That(binding).Contains("ENABLE ROW LEVEL SECURITY");

        await Assert
            .That(binding)
            .Contains(
                "USING (\"tenant_id\" = (SELECT NULLIF(current_setting('school.tenant_id', true), '')::uuid))"
            );

        await Assert.That(binding).Contains("DEFAULT NULLIF(current_setting('app.actor', true)");
        await Assert.That(binding).DoesNotContain("FORCE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task The_record_of_the_session_requires_every_value()
    {
        var record = Generated("SessionValues");

        await Assert.That(record).Contains("public required global::System.Guid TenantId");
        await Assert.That(record).Contains("public required string Actor");
        await Assert.That(record).Contains("\"app.actor\"");
    }
}
