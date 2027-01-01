using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A function that is declared without a type, and its call as a command of a mutation (110).</summary>
public sealed class FunctionWithoutResultTests
{
    private const string Functions = """
        function lock_key(key: Long) = postgres::"pg_catalog.pg_advisory_xact_lock", sqlite::"lock_key"
        function shared(key: Long) = "pg_advisory_xact_lock_shared"
        function own_lock(key: Long) = postgres::"mine.pg_advisory_xact_lock", sqlite::"own_lock"
        function notify(channel: String, text: String?) = "pg_notify"
        function refresh(id: Uuid) = "refresh_it"
        function only_here(key: Long) = postgres::"only_here"
        function next_number(): Long = "next_number"
        function next_for(key: Long): Long = "next_for"
        function net(a: Long, b: Long) { a - b }

        """;

    private const string Delete = "delete Tag t where t.id == id";

    private const string Insert = "insert Tag t { t.id = id; t.label = \"a\"; t.article.id = id }";

    private static string Mutation(string body) =>
        $"{Functions}mutation m(id: Uuid, n: Long, text: String?) {{ {body} }}";

    private static string[] Errors(string units) =>
        [
            .. UnitRun
                .Diagnostics(units)
                .Where(x => !x.StartsWith("ORM585", StringComparison.Ordinal)),
        ];

    [Test]
    [Arguments("notify(\"a\", text)")]
    [Arguments("app.notify(\"a\", \"b\"); refresh(id)")]
    [Arguments("own_lock(next_for(n))\n own_lock(net(n, 1))")]
    [Arguments("atomic { lock_key(n); shared(1) }")]
    [Arguments(
        "with key = (insert Tag t { t.id = id; t.label = \"a\"; t.article.id = id } returning t.id)\n refresh(key)"
    )]
    [Arguments("notify(\"a\", text ?? \"b\")")]
    public async Task A_mutation_of_calls_alone_gives_nothing(string body)
    {
        var units = Mutation(body);

        await Assert.That(Errors(units)).IsEmpty();
        await Assert.That(UnitRun.Generated(units)).Contains("Tasks.ValueTask M(");
        await Assert.That(UnitRun.CompileErrors(units).Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    [Arguments("own_lock(n); " + Delete, "ValueTask<int> M(")]
    [Arguments(Delete + "; own_lock(n)", "ValueTask<int> M(")]
    [Arguments(
        Delete + " returning one t.label; own_lock(n); refresh(id)",
        "ValueTask<string?> M("
    )]
    [Arguments(
        Delete
            + " returning one t.label\n with key = ("
            + Insert
            + " returning t.id)\n refresh(key)",
        "ValueTask<string?> M("
    )]
    [Arguments(
        "with label = atomic { lock_key(n); "
            + Delete
            + " returning one t.label; own_lock(n) }\n insert Tag t { t.id = id; t.label = label; t.article.id = id }",
        "ValueTask<int> M("
    )]
    public async Task A_call_leaves_the_result_to_the_other_commands(string body, string signature)
    {
        var units = Mutation(body);

        await Assert.That(Errors(units)).IsEmpty();
        await Assert.That(UnitRun.Generated(units)).Contains(signature);
        await Assert.That(UnitRun.CompileErrors(units).Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task It_is_a_statement_of_its_own()
    {
        var generated = UnitRun.Generated(Mutation($"atomic {{ lock_key(n); {Delete} }}"));

        await Assert
            .That(generated)
            .Contains("SELECT \"pg_catalog\".\"pg_advisory_xact_lock\"($1)")
            .And.Contains("DELETE FROM");
    }

    // (a) to (e) of what is refused, each at its place.
    [Test]
    [Arguments(
        "next_number()",
        "ORM374 'next_number()': 'next_number' is not called in a mutation by itself: nothing would read its value; use it, or declare the function without a type where it does not matter"
    )]
    [Arguments(
        Delete + "; app.next_for(n)",
        "ORM374 'app.next_for(n)': 'app.next_for' is not called in a mutation by itself: nothing would read its value"
    )]
    [Arguments(
        "net(1, 2)",
        "ORM374 'net(1, 2)': 'net' is not called in a mutation by itself: it only computes, so alone it does nothing; remove the call"
    )]
    [Arguments(
        "lower(\"A\")",
        "ORM374 'lower(\"A\")': 'lower' is not called in a mutation by itself: it only computes"
    )]
    [Arguments(
        "with l = (lock_key(n)); " + Delete,
        "ORM374 'lock_key(n)': 'lock_key' is not called in a 'with': it gives nothing to hold; write the call without 'with'"
    )]
    [Arguments(
        "with l = atomic { shared(n); lock_key(n) }; " + Delete,
        "ORM374 'lock_key(n)': 'lock_key' is not called in a 'with': it gives nothing to hold"
    )]
    [Arguments(
        "with l = atomic { with k = (" + Insert + "); refresh(id) }; " + Delete,
        "ORM374 'refresh(id)': 'refresh' is not called in a 'with': it gives nothing to hold"
    )]
    [Arguments(
        "with l = (next_number()); " + Delete,
        "ORM374 'next_number()': 'next_number' is not called in a 'with': a 'with' holds what a command gives"
    )]
    [Arguments(
        "delete Article a where a.words == lock_key(n)",
        "ORM374 'lock_key(n)': 'lock_key' is not called in an expression: it is declared without a type, so it gives nothing; write the type if the database gives a value, or call it alone in a mutation"
    )]
    [Arguments(
        "insert Tag t { t.id = id; t.label = lock_key(n); t.article.id = id }",
        "ORM374 'lock_key(n)': 'lock_key' is not called in an expression"
    )]
    [Arguments(
        "own_lock(lock_key(n))",
        "ORM374 'lock_key(n)': 'lock_key' is not called in an expression"
    )]
    [Arguments("lock_key()", "ORM373 'lock_key()'")]
    [Arguments("lock_key(text)", "ORM373 'text'")]
    [Arguments("lock_key(null)", "ORM001 'null'")]
    [Arguments("missing(n)", "ORM372 'missing(n)'")]
    [Arguments("own_lock(t.id)", "ORM022 't'")]
    [Arguments("count(n)", "ORM001 'count'")]
    [Arguments("own_lock(n) " + Delete, "ORM655")]
    [Arguments("own_lock(n) + 1", "ORM001 '+'")]
    [Arguments("text.length()", "ORM001")]
    public async Task What_is_no_command_is_an_error(string body, string expected)
    {
        var said = Errors(Mutation(body));

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith(expected);
    }

    [Test]
    [Arguments("query q(n: Long) { lock_key(n) }")]
    [Arguments("query q(n: Long) { from t in Tag lock_key(n) select t }")]
    [Arguments("query q(n: Long) { from t in Tag select t\n lock_key(n) }")]
    [Arguments("query q(n: Long) { let a = n; lock_key(n) select { a = a } }")]
    public async Task Alone_in_a_query_it_is_an_error(string query)
    {
        var said = Errors(Functions + query);

        await Assert.That(said).HasSingleItem();

        await Assert
            .That(said[0])
            .StartsWith(
                "ORM374 'lock_key': 'lock_key' is not called in a query: a query only reads; call it in a mutation"
            );
    }

    [Test]
    [Arguments("query q(n: Long) { from t in Tag where lock_key(n) == 1 select t }", "ORM374")]
    [Arguments("query q(n: Long) { from t in Tag select { a = lock_key(n) } }", "ORM374")]
    [Arguments("query q(n: Long) { select lock_key(n) }", "ORM374")]
    [Arguments("function f(n: Long): Long { lock_key(n) }", "ORM374")]
    [Arguments("function f(n: Long) { lock_key(n) }", "ORM374")]
    [Arguments("entity E { id: Long @primary @default(lock_key(1)) }", "ORM156")]
    [Arguments("entity E { id: Long @primary; rules { index(lock_key(id)) } }", "ORM508")]
    [Arguments("entity E { id: Long @primary; rules { check(lock_key(id) == 1) } }", "ORM374")]
    [Arguments(
        "entity E { id: Long @primary; rules { postgres::policy(lock_key(id) == 1) } }",
        "ORM374"
    )]
    [Arguments("view V { from t in Tag select { a = lock_key(1) } }", "ORM374")]
    public async Task Where_a_value_is_asked_for_it_is_an_error(string declaration, string expected)
    {
        var said = Errors(Functions + declaration);

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith(expected);
    }

    [Test]
    [Arguments("notify(\"a\", label); " + Delete + " returning one t.label")]
    [Arguments(Delete + " returning one t.label; notify(\"a\", label)")]
    public async Task What_a_block_gives_is_not_known_inside_of_it(string block)
    {
        var said = Errors(Mutation($"with label = atomic {{ {block} }}; notify(\"b\", label)"));

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM012 'label'");
    }

    [Test]
    [Arguments("notify(\"b\", label)")]
    [Arguments("delete Tag t where t.label == label")]
    public async Task What_a_block_that_ends_in_a_call_gives_is_known_after_it(string after)
    {
        var units = Mutation(
            $"with label = atomic {{ {Delete} returning one t.label; notify(\"a\", text) }}; {after}"
        );

        await Assert.That(Errors(units)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(units).Select(x => x.ToString())).IsEmpty();
    }

    // Alone it is read as the block.
    [Test]
    public async Task A_function_named_as_the_block_is_called_with_its_module()
    {
        const string function = "function atomic(key: Long) = \"f\"\n";

        await Assert.That(Errors(function + "mutation m(n: Long) { app.atomic(n) }")).IsEmpty();

        await Assert
            .That(Errors(function + "mutation m(n: Long) { atomic(n) }")[0])
            .Contains("'mode:'");
    }

    // The block was refused already, and nothing of it is a 'refresh'.
    [Test]
    [Arguments("with x = atomic { with k = (" + Delete + ") }; own_lock(n)")]
    [Arguments("with k = (" + Delete + "); with x = atomic { }; own_lock(n)")]
    public async Task A_block_that_gives_nothing_to_a_name_is_told_once(string body)
    {
        var said = Errors(Mutation(body));

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM543 'atomic'");
    }

    // Before anything is sent, and only where no block 'atomic' holds the lock.
    [Test]
    [Arguments("lock_key(n)", true)]
    [Arguments("shared(n)", true)]
    [Arguments(Delete + "; shared(n)", true)]
    [Arguments("atomic { lock_key(n) }; shared(n)", true)]
    [Arguments("atomic { lock_key(n); shared(n) }", false)]
    [Arguments("own_lock(n)", false)]
    public async Task A_lock_of_a_transaction_asks_for_one(string body, bool isAsked)
    {
        const string asks = "__session.RequireTransactionForLock();";
        const string sends = "= new global::Goodb.Abstractions.Querying.SqlStatement";
        var generated = UnitRun.Generated(Mutation(body));
        var method = generated[generated.IndexOf(" M(", StringComparison.Ordinal)..];

        await Assert.That(method.Contains(asks, StringComparison.Ordinal)).IsEqualTo(isAsked);

        if (isAsked)
        {
            await Assert
                .That(method.IndexOf(asks, StringComparison.Ordinal))
                .IsLessThan(method.IndexOf(sends, StringComparison.Ordinal));
        }
    }

    [Test]
    public async Task Without_a_name_for_a_database_it_is_refused_there()
    {
        var generated = UnitRun.Generated(Mutation("only_here(n)"));

        await Assert.That(generated).Contains("NotSupportedException").And.Contains("only_here");
    }

    // It may write, so what comes before it may stay alone.
    [Test]
    public async Task It_counts_among_what_may_stay_half_written()
    {
        const string several = """
            record NewTag { id: Uuid; label: String; article: Uuid }
            mutation m(rows: List<NewTag>, n: Long) {
              insert Tag t from x in rows { t.id = x.id; t.label = x.label; t.article.id = x.article } returning t.id
              own_lock(n)
            }
            """;

        await Assert
            .That(UnitRun.Diagnostics(Functions + several))
            .HasSingleItem()
            .And.Contains(x => x.StartsWith("ORM585", StringComparison.Ordinal));
    }

    [Test]
    [MatrixDataSource]
    public async Task What_is_generated_compiles_for_every_database(
        [Matrix("PostgreSql", "Sqlite", "PostgreSql|Sqlite")] string databases,
        [Matrix(
            "f(1)",
            "f(1); refresh Kept",
            "refresh Kept; f(1); refresh Kept",
            "atomic { f(1); refresh Kept }; lock(1)",
            "f(1); delete Job j where j.id == 1; f(2)",
            "with n = (update Job j where j.id == 1 set { j.words = 2 }); f(n); refresh Kept"
        )]
            string body
    )
    {
        var schema = new TestAdditionalText(
            "schema/app.goql",
            $$"""
            module app
            entity Job { id: Int @primary; words: Int }
            @materialized view Kept { from j in Job select { j.id; j.words } rules { primary(id) } }
            function f(a: Int) = "f"
            function lock(a: Long) = "pg_advisory_xact_lock"
            mutation m() { {{body}} }
            """
        );

        var properties = new Dictionary<string, string>
        {
            [TestOptionsProvider.Databases] = databases,
        };

        var errors = GeneratedCodeCompilation.Errors(
            [schema],
            string.Empty,
            properties,
            ["CS1998"]
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }
}
