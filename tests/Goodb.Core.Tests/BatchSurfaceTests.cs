using System.Reflection;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Core.Tests;

/// <summary>
/// The application holds what gives the result of a batch and the provider what takes its answer (053): neither is a
/// cast away from the other.
/// </summary>
public sealed class BatchSurfaceTests
{
    [Test]
    [Arguments(typeof(StatementBatch), "AddCount,AddRow,AddRows")]
    [Arguments(typeof(BatchedRow<>), "RowsAffected,Value")]
    [Arguments(typeof(BatchedCount), "RowsAffected")]
    [Arguments(
        typeof(PreparedStatement),
        "BindParameters,CommandsOn,DuplicateKeyInList,LocksRows,MayTakeLong,PolicedCommands,PolicedTables,Sql,UnitReadsSessionValues"
    )]
    public async Task What_the_application_holds_takes_no_answer(Type held, string members)
    {
        await Assert.That(PublicMembersOf(held)).IsEqualTo(members);
    }

    // A struct with a private field: no cast, checked or not, reaches what the provider holds.
    [Test]
    [Arguments(typeof(BatchedRow<>))]
    [Arguments(typeof(BatchedCount))]
    public async Task A_result_is_not_what_the_provider_holds(Type held)
    {
        await Assert.That(held.IsValueType).IsTrue();
        await Assert.That(held.GetInterfaces()).IsEmpty();
    }

    [Test]
    public async Task The_port_takes_statements_as_a_session_admitted_them()
    {
        var parameters = typeof(IDbSession)
            .GetMethods()
            .SelectMany(x => x.GetParameters())
            .Select(x => x.ParameterType);

        await Assert.That(parameters).DoesNotContain(typeof(PreparedStatement));
    }

    [Test]
    public async Task A_statement_that_no_session_admitted_says_so()
    {
        await Assert
            .That(() => default(AdmittedStatement).Prepared)
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_row_that_no_batch_gave_says_so()
    {
        await Assert
            .That(() => default(BatchedRow<int>).Value)
            .Throws<InvalidOperationException>()
            .WithMessageContaining("BatchedRow");

        await Assert
            .That(() => default(BatchedRow<int>).RowsAffected)
            .Throws<InvalidOperationException>()
            .WithMessageContaining("BatchedRow");
    }

    [Test]
    public async Task A_count_that_no_batch_gave_says_so()
    {
        await Assert
            .That(() => default(BatchedCount).RowsAffected)
            .Throws<InvalidOperationException>()
            .WithMessageContaining("BatchedCount");
    }

    [Test]
    public async Task A_statement_over_a_table_with_a_policy_is_not_admitted_without_a_word()
    {
        var statement = new PreparedStatement("SELECT 1")
        {
            PolicedTables =
            [
                new PolicedTable("\"m\".\"e\"", "m.E", "p", true, typeof(object), "c"),
            ],
        };

        await Assert.That(() => new AdmittedStatement(statement)).Throws<ArgumentException>();
    }

    private static string PublicMembersOf(Type type)
    {
        const BindingFlags declared =
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        var names = type.GetProperties(declared)
            .Select(x => x.Name)
            .Concat(type.GetMethods(declared).Where(x => !x.IsSpecialName).Select(x => x.Name))
            .Distinct()
            .Order(StringComparer.Ordinal);

        return string.Join(",", names);
    }
}
