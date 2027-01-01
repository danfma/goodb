using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 069: what a statement says it runs on a table with a policy of one command.
public sealed class CommandPolicyEmitTests
{
    private const string Commands = "global::Goodb.Abstractions.Querying.PolicyCommands.";

    private const string Schema = """
        module school

        session tenant_id: Uuid

        entity Student {
            id: Uuid @primary
            tenant_id: Uuid @default(session.tenant_id)
            name: String

            rules {
              postgres::policy(tenant_id == session.tenant_id)
              postgres::policy(true, to: "janitor", for: "select")
              postgres::policy(true, to: "janitor", for: "insert", name: "janitor_insert")
            }
        }

        entity Course {
            id: Uuid @primary
            tenant_id: Uuid @default(session.tenant_id)

            rules {
              postgres::policy(tenant_id == session.tenant_id)
              postgres::policy(true, to: "janitor")
            }
        }

        query students() {
            from s in Student
            select s
        }

        query locked_students() {
            from s in Student
            lock s to delete
            select s
        }

        entity Seat {
            id: Uuid @primary
            student: Student
        }

        query locked_by_a_path() {
            from s in Seat
            lock s.student to keep
            select s
        }

        query courses() {
            from c in Course
            select c
        }

        mutation enroll(id: Uuid, name: String) {
            insert Student s {
                s.id = id
                s.name = name
            }
        }

        mutation enroll_returning(id: Uuid, name: String) {
            insert Student s {
                s.id = id
                s.name = name
            }
            returning s
        }

        mutation enroll_again(id: Uuid, name: String) {
            insert Student s matched by s.id {
                s.id = id
                s.name = name
            }
            else update { s.name = name }
            returning s.id
        }

        mutation rename(id: Uuid, name: String) {
            update Student s
            where s.id == id
            set { s.name = name }
        }

        mutation leave(id: Uuid) {
            delete Student s
            where s.id == id
        }
        """;

    private static string Generated(string schema) =>
        string.Join(
            "\n",
            GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/school.goql", schema))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .GeneratedTrees.Select(x => x.ToString())
        );

    private static string MethodNamed(string name)
    {
        var generated = Generated(Schema);
        var start = generated.IndexOf($" {name}(", System.StringComparison.Ordinal);
        var next = generated.IndexOf("        public ", start, System.StringComparison.Ordinal);

        return next < 0 ? generated[start..] : generated[start..next];
    }

    [Test]
    [Arguments("Students", "Select")]
    [Arguments("LockedStudents", "Select|Update")]
    [Arguments("LockedByAPath", "Select|Update")]
    [Arguments("Enroll", "Insert")]
    [Arguments("EnrollReturning", "Select|Insert")]
    [Arguments("EnrollAgain", "Select|Insert|Update")]
    [Arguments("Rename", "Select|Update")]
    [Arguments("Leave", "Select|Delete")]
    public async Task A_statement_says_the_commands_it_runs(string method, string commands)
    {
        var listed = string.Join(" | ", commands.Split('|').Select(x => Commands + x));

        await Assert
            .That(MethodNamed(method))
            .Contains(
                $"PolicedCommands = [new(global::Schema.School.StudentBinding.Policed, {listed})]"
            );
    }

    // Its policies are all for every command, so there is nothing to tell apart.
    [Test]
    public async Task A_table_without_a_policy_of_one_command_says_none()
    {
        var courses = MethodNamed("Courses");

        await Assert.That(courses).Contains("PolicedTables");
        await Assert.That(courses).DoesNotContain("PolicedCommands");
    }

    [Test]
    public async Task Each_policy_of_a_command_says_it_to_the_check()
    {
        var generated = Generated(Schema);

        await Assert
            .That(generated)
            .Contains($"{{ Commands = {Commands}Insert }}")
            .And.Contains("\"student_janitor_select_policy\"");

        await Assert
            .That(generated)
            .Contains("FOR SELECT TO \"janitor\" USING (TRUE); ")
            .And.Contains("FOR INSERT TO \"janitor\" WITH CHECK (TRUE); ");
    }
}
