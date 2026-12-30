using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The block <c>atomic</c> of a mutation (070): what is accepted, what is refused and what is generated.</summary>
public sealed class AtomicBlockTests
{
    private const string Insert =
        "insert Tag t { t.id = id; t.label = label; t.article.id = article }";

    private const string Other =
        "insert Tag u { u.id = other; u.label = label; u.article.id = article }";

    private const string Signature =
        "mutation m(id: Uuid, other: Uuid, article: Uuid, label: String)";

    private const string Transaction = "JoinOrBeginTransactionAsync(";
    private const string Checkpoint = "BeginCheckpointAsync(";
    private const string Required = "RequireTransactionForCheckpoint()";
    private const string Commit = ".CommitAsync(";
    private const string Batch = "ExecuteBatchAsync(";

    [Test]
    [Arguments("atomic")]
    [Arguments("atomic(mode: \"transaction\")")]
    public async Task A_block_of_the_transaction_mode_joins_or_begins_one(string opening)
    {
        var generated = Generated($"{Signature} {{ {opening} {{ {Insert}; {Other} }} }}");

        await Assert.That(generated).Contains(Transaction);
        await Assert.That(generated).Contains(Commit);
        await Assert.That(generated).Contains(Batch);
        await Assert.That(generated).DoesNotContain(Checkpoint);
        await Assert.That(generated).DoesNotContain(Required);
    }

    [Test]
    public async Task A_block_of_the_checkpoint_mode_requires_a_transaction_before_anything_runs()
    {
        var generated = Generated(
            $"{Signature} {{ {Insert}; atomic(mode: \"checkpoint\") {{ {Other} }} }}"
        );

        await Assert.That(generated).Contains(Checkpoint);
        await Assert.That(generated).Contains(Commit);
        await Assert.That(generated).DoesNotContain(Transaction);

        await Assert
            .That(generated.IndexOf(Required, StringComparison.Ordinal))
            .IsLessThan(generated.IndexOf("ExecuteWriteAsync(", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_block_of_one_command_is_still_opened()
    {
        var generated = Generated($"{Signature} {{ atomic {{ {Insert} }} }}");

        await Assert.That(generated).Contains(Transaction);
        await Assert.That(generated).Contains(Commit);
    }

    // Outside of a block nothing is opened, also when the statements take more than one round trip.
    [Test]
    [Arguments(
        "with n = (delete Tag t where t.id == id); insert Article a { a.id = other; a.words = n; a.title = label; a.price = 0; a.done = false; a.created = std::now(); a.order = 1; a.writer.id = article }"
    )]
    [Arguments("delete Tag t where t.id == id; delete Tag u where u.id == other")]
    [Arguments(
        "insert Tag t { t.id = id; t.label = label; t.article.id = article }; insert Tag u { u.id = other; u.label = label; u.article.id = article }"
    )]
    public async Task Outside_of_a_block_nothing_is_opened(string body)
    {
        var generated = Generated($"{Signature} {{ {body} }}");

        await Assert.That(generated).DoesNotContain(Transaction);
        await Assert.That(generated).DoesNotContain(Checkpoint);
        await Assert.That(generated).DoesNotContain(Commit);
    }

    // The statements of a block never travel with those outside of it.
    [Test]
    public async Task A_run_ends_where_a_block_starts_or_ends()
    {
        var generated = Generated(
            $"{Signature} {{ {Insert}; atomic {{ {Other} }}; delete Tag t where t.id == id }}"
        );

        await Assert.That(generated).DoesNotContain(Batch);
    }

    [Test]
    public async Task Each_block_opens_and_commits_its_own()
    {
        var generated = Generated($"{Signature} {{ atomic {{ {Insert} }}; atomic {{ {Other} }} }}");

        await Assert.That(generated.Split(Transaction).Length - 1).IsEqualTo(2);
        await Assert.That(generated.Split(Commit).Length - 1).IsEqualTo(2);
    }

    [Test]
    public async Task A_binding_takes_what_the_last_command_of_a_block_gives()
    {
        var generated = Generated(
            "mutation m(id: Uuid, other: Uuid) { "
                + "with total = atomic { delete Tag t where t.id == id; delete Tag u where u.id == other }; "
                + "update Article a where a.id == id set { a.words = total } }"
        );

        await Assert.That(generated).Contains("var total = ");
    }

    [Test]
    public async Task A_block_that_is_last_gives_the_result_of_the_mutation()
    {
        var generated = Generated(
            "mutation m(id: Uuid, other: Uuid) { atomic { delete Tag t where t.id == id; delete Tag u where u.id == other } }"
        );

        await Assert.That(generated).Contains("ValueTask<int> M(");
    }

    // The word is a word only where a command starts and '{' or '(' follows it.
    [Test]
    [Arguments("mutation m(atomic: Uuid) { atomic { delete Tag t where t.id == atomic } }")]
    [Arguments("mutation atomic(id: Uuid) { delete Tag atomic where atomic.id == id }")]
    [Arguments(
        "mutation m(id: Uuid) { atomic { with atomic = (delete Tag t where t.id == id); update Article a where a.id == id set { a.words = atomic } } }"
    )]
    [Arguments("query q() { from atomic in Tag order by atomic.label select atomic }")]
    public async Task A_name_that_is_atomic_keeps_working(string unit) =>
        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();

    [Test]
    [Arguments("atomic(mode: \"savepoint\")", "\"savepoint\"")]
    [Arguments("atomic(mode: \"Transaction\")", "\"Transaction\"")]
    [Arguments("atomic(mode: checkpoint)", "checkpoint")]
    public async Task A_mode_that_is_not_one_of_the_two_is_refused(string opening, string found)
    {
        var diagnostics = UnitRun.Diagnostics($"{Signature} {{ {opening} {{ {Insert} }} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"ORM540 ");
        await Assert.That(diagnostics[0]).Contains(found);
        await Assert.That(diagnostics[0]).Contains("\"transaction\" or \"checkpoint\"");
    }

    [Test]
    [Arguments("atomic { atomic { delete Tag t where t.id == id } }")]
    [Arguments("atomic(mode: \"checkpoint\") { atomic { delete Tag t where t.id == id } }")]
    [Arguments(
        "atomic { delete Tag t where t.id == id; atomic { delete Tag u where u.id == id } }"
    )]
    [Arguments(
        "atomic { with n = atomic { delete Tag t where t.id == id }; delete Tag u where u.id == id }"
    )]
    public async Task A_block_in_a_block_is_refused(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"mutation m(id: Uuid) {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM541 'atomic'");
    }

    [Test]
    [Arguments("query q() { atomic { from t in Tag select t } }")]
    [Arguments("query q() { from t in Tag atomic { } select t }")]
    [Arguments("query q() { atomic(mode: \"checkpoint\") { from t in Tag select t } }")]
    public async Task A_block_in_a_query_is_refused(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics[0]).StartsWith("ORM542 'atomic'");
    }

    [Test]
    [Arguments("atomic { }")]
    [Arguments("atomic { with n = (delete Tag t where t.id == id) }")]
    public async Task A_block_that_does_not_end_in_a_command_is_refused(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"mutation m(id: Uuid) {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM543 'atomic'");
    }

    [Test]
    public async Task A_name_bound_inside_of_a_block_is_not_seen_after_it()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid) { "
                + "atomic { with n = (delete Tag t where t.id == id); delete Tag u where u.id == id }; "
                + "update Article a where a.id == id set { a.words = n } }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("'n'");
    }

    [Test]
    public async Task A_name_is_bound_once_in_a_mutation_also_across_blocks()
    {
        var diagnostics = UnitRun.DiagnosticIds(
            "mutation m(id: Uuid) { "
                + "atomic { with n = (delete Tag t where t.id == id); delete Tag u where u.id == id }; "
                + "with n = (delete Tag v where v.id == id); delete Tag w where w.id == id }"
        );

        await Assert.That(diagnostics).IsEquivalentTo(["ORM130"]);
    }

    // One name, one thing: what a block gives, and what a command writes, share no name.
    [Test]
    [Arguments("with x = atomic { delete Tag x where x.id == id }; delete Tag u where u.id == id")]
    [Arguments(
        "delete Tag x where x.id == id; with x = (delete Tag t where t.id == id); delete Tag u where u.id == id"
    )]
    [Arguments(
        "atomic { delete Tag x where x.id == id }; with x = (delete Tag t where t.id == id); delete Tag u where u.id == id"
    )]
    public async Task A_binding_and_the_alias_of_a_command_do_not_share_a_name(string body)
    {
        var diagnostics = UnitRun.DiagnosticIds($"mutation m(id: Uuid) {{ {body} }}");

        await Assert.That(diagnostics).IsEquivalentTo(["ORM064"]);
    }

    [Test]
    public async Task Two_commands_use_the_same_alias()
    {
        var diagnostics = UnitRun
            .Diagnostics(
                "mutation m(id: Uuid) { delete Tag t where t.id == id; atomic { delete Tag t where t.id == id } }"
            )
            .Where(x => !x.StartsWith("ORM585 ", StringComparison.Ordinal));

        await Assert.That(diagnostics).IsEmpty();
    }

    private static string Generated(string unit)
    {
        var problems = UnitRun
            .Diagnostics(unit)
            .Where(x => !x.StartsWith("ORM585 ", StringComparison.Ordinal))
            .ToArray();

        if (problems.Length > 0)
        {
            throw new InvalidOperationException(string.Join("\n", problems));
        }

        return UnitRun.Generated(unit);
    }
}
