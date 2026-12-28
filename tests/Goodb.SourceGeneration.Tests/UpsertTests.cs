using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>insert … on conflict</c> (023): what is refused, the SQL and the signatures.</summary>
public sealed class UpsertTests
{
    private const string Schema = """
        module shop;

        @unique(owner, shelf)
        entity Item {
          id: Int @primary;
          code: String @unique;
          stock: Int;
          name: String;
          note: String?;
          at: DateTime?;
          owner: Owner;
          shelf: Int;
        }

        entity Owner { id: Int @primary; name: String; }

        entity Page { id: Int @primary; body: String; version: Int @concurrency; }
        """;

    private const string Parameters = "id: Int, code: String, stock: Int, name: String, owner: Int";

    private const string InsertItem =
        "insert Item i { i.id = id i.code = code i.stock = stock i.name = name i.owner = owner i.shelf = 1 }";

    [Test]
    [Arguments("i.stock")]
    [Arguments("i.id, i.code")]
    [Arguments("i.owner")]
    [Arguments("i.shelf")]
    [Arguments("i.id, i.id")]
    [Arguments("i.owner, i.owner")]
    [Arguments("i.missing")]
    [Arguments("")]
    public async Task A_target_that_is_not_a_key_is_refused_with_the_keys_that_exist(string target)
    {
        var diagnostics = Diagnostics($"on conflict ({target}) ignore");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM090 ");
        await Assert.That(diagnostics[0]).Contains("(id), (code), (owner, shelf)");
    }

    [Test]
    [Arguments("i.id")]
    [Arguments("i.code")]
    [Arguments("i.owner, i.shelf")]
    [Arguments("i.shelf, i.owner")]
    public async Task Each_key_is_a_target_in_any_order(string target)
    {
        await Assert.That(Diagnostics($"on conflict ({target}) ignore")).IsEmpty();
    }

    [Test]
    [Arguments("on conflict (i.id) update { i.id = id }", "ORM091")]
    [Arguments("on conflict (i.owner, i.shelf) update { i.owner = owner }", "ORM091")]
    [Arguments("on conflict (i.owner, i.shelf) update { i.shelf += 1 }", "ORM091")]
    [Arguments("on conflict (i.id) update { }", "ORM059")]
    [Arguments("on conflict (i.id) update { i.name = name i.name = name }", "ORM028")]
    [Arguments("on conflict (i.id) update { i.missing = name }", "ORM011")]
    [Arguments("on conflict (i.id) update { i.name = ghost }", "ORM012")]
    [Arguments("on conflict (i.id) update { i.stock = name }", "ORM058")]
    [Arguments("on conflict (i.id) update { i.stock = \"many\" }", "ORM058")]
    [Arguments("on conflict (i.id) update { i.name += std::now() }", "ORM065")]
    [Arguments("on conflict (i.id) update { i.owner += 1 }", "ORM065")]
    [Arguments("on conflict (i.id) update { i.name = i.owner.name }", "ORM065")]
    [Arguments("on conflict (i.id) update { i.name = i.note }", "ORM065")]
    [Arguments("on conflict (i.id) ignore returning i.note", "ORM093")]
    // 'where' after the target says which partial index it is (063), and a key is none.
    [Arguments("on conflict (i.id) where i.stock > 0 update { i.name = name }", "ORM514")]
    public async Task A_clause_that_cannot_be_honored_is_refused(string clause, string id)
    {
        var diagnostics = Diagnostics(clause);

        await Assert.That(diagnostics.Select(x => x.Split(' ')[0])).IsEquivalentTo([id]);
    }

    [Test]
    [Arguments("on conflict (i.id) update { i.name = old.name }", "previous row")]
    [Arguments("on conflict (i.id) update { i.stock += old.stock }", "previous row")]
    [Arguments("on conflict (i.id) update { i.name = name } returning old", "previous row")]
    [Arguments("on conflict (i.id) update { i.name = name } returning old.name", "previous row")]
    [Arguments(
        "on conflict (i.id) update { i.name = name } returning { i.id, old.name }",
        "previous row"
    )]
    [Arguments("on conflict (i.id) update where i.stock > 0 { i.name = name }", "condition")]
    [Arguments("on conflict (i.id) update { i.name = name } where i.stock > 0", "condition")]
    [Arguments("on conflict (i.id) update { i.name = name } when name", "condition")]
    [Arguments("on conflict (i.id) ignore where i.stock > 0", "condition")]
    [Arguments(", { i.id = 2 }", "many rows")]
    [Arguments("{ i.id = 2 }", "many rows")]
    [Arguments("returning i on conflict (i.id) ignore", "before 'returning'")]
    public async Task What_is_outside_the_scope_is_named(string clause, string named)
    {
        var diagnostics = Diagnostics(clause);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM093 ");
        await Assert.That(diagnostics[0]).Contains(named);
    }

    [Test]
    [Arguments("insert Item i in codes { i.id = id }", "many rows")]
    [Arguments("insert Item i [ { i.id = id } ]", "many rows")]
    [Arguments("insert Item i values { i.id = id }", "many rows")]
    [Arguments("for code in codes insert Item i { i.id = id }", "many rows")]
    [Arguments(
        "update Item i where i.id == id set { i.name = \"a\" } on conflict (i.id) ignore",
        "only an 'insert'"
    )]
    [Arguments("delete Item i where i.id == id on conflict (i.id) ignore", "only an 'insert'")]
    public async Task A_statement_that_is_not_an_upsert_of_one_row_is_named(
        string statement,
        string named
    )
    {
        var diagnostics = Run($"mutation m(id: Int, codes: List<String>) {{ {statement} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM093 ");
        await Assert.That(diagnostics[0]).Contains(named);
    }

    [Test]
    [Arguments("on conflict (i.id) update { i.name = \"old\" }")]
    [Arguments("on conflict (i.id) update { i.name = name i.note = \"old\" } returning { i.id }")]
    public async Task A_text_that_says_old_is_a_value(string clause)
    {
        await Assert.That(Diagnostics(clause)).IsEmpty();
    }

    [Test]
    [Arguments("on conflict (i.id) updat { i.name = name } returning i")]
    [Arguments("on conflict (id) ignore returning i")]
    [Arguments("on conflict i.id ignore")]
    [Arguments("on conflict (i.id) update { i.name := name } returning i")]
    public async Task A_clause_that_cannot_be_read_is_reported_once(string clause)
    {
        await Assert.That(Diagnostics(clause).Length).IsEqualTo(1);
    }

    [Test]
    public async Task A_parameter_or_a_binding_called_old_is_one()
    {
        var parameter = Run(
            $"mutation m({Parameters}, old: String) {{ {InsertItem} on conflict (i.id) update {{ i.name = old }} }}"
        );

        var binding = Run(
            $"mutation m({Parameters}) {{ with old = (insert Owner o {{ o.id = owner o.name = name }} returning o.name) {InsertItem} on conflict (i.id) update {{ i.name = old }} }}"
        );

        await Assert.That(parameter).IsEmpty();
        await Assert.That(binding).IsEmpty();
    }

    [Test]
    public async Task Ignore_in_a_binding_is_refused()
    {
        var diagnostics = Run(
            $"mutation m({Parameters}) {{ with a = ({InsertItem} on conflict (i.id) ignore) {InsertItem} }}"
        );

        await Assert.That(diagnostics.Select(x => x.Split(' ')[0])).IsEquivalentTo(["ORM092"]);
    }

    [Test]
    public async Task A_binding_is_checked_against_the_members_the_update_block_writes()
    {
        var diagnostics = Run(
            $"mutation m({Parameters}) {{ with a = (insert Owner o {{ o.id = owner o.name = name }}) {InsertItem} on conflict (i.id) update {{ i.name = a }} }}"
        );

        await Assert.That(diagnostics.Select(x => x.Split(' ')[0])).IsEquivalentTo(["ORM044"]);
    }

    [Test]
    public async Task The_statement_is_one_insert_with_the_stored_row_on_the_right_side()
    {
        var generated = Generated(
            $"mutation m({Parameters}) {{ {InsertItem} on conflict (i.shelf, i.owner) update {{ i.stock += stock i.name = name }} returning i.id }}"
        );

        await Assert
            .That(generated)
            .Contains(
                "INSERT INTO \"shop\".\"item\" AS \"i\" (\"id\", \"code\", \"stock\", \"name\", \"owner_id\", \"shelf\") VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT (\"shelf\", \"owner_id\") DO UPDATE SET \"stock\" = \"i\".\"stock\" + $7, \"name\" = $8 RETURNING \"id\""
            );
        await Assert.That(generated).Contains("INSERT INTO \"shop.item\" AS \"i\"");
    }

    [Test]
    public async Task Ignore_returns_a_value_that_may_be_missing()
    {
        var source = $$"""
            mutation whole({{Parameters}}) { {{InsertItem}} on conflict (i.id) ignore }
            mutation key({{Parameters}}) { {{InsertItem}} on conflict (i.id) ignore returning i.id }
            mutation part({{Parameters}}) { {{InsertItem}} on conflict (i.id) ignore returning { i.id, i.note } }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("ValueTask<Item?> Whole(");
        await Assert.That(generated).Contains("ValueTask<int?> Key(");
        await Assert.That(generated).Contains("ValueTask<PartResult?> Part(");
        await Assert.That(generated).Contains("DO NOTHING RETURNING \"id\"");
        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{source}", string.Empty))
            .IsEmpty();
    }

    [Test]
    public async Task Upserts_of_a_group_and_with_a_parameter_named_session_compile()
    {
        var source = $$"""
            group items {
              mutation keep({{Parameters}}, session: Int) { {{InsertItem}} on conflict (i.id) ignore }
              mutation put({{Parameters}}) { with a = (insert Owner o { o.id = owner o.name = name } on conflict (o.id) update { o.name = name }) {{InsertItem}} on conflict (i.id) ignore returning i.code }
            }
            """;

        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{source}", string.Empty))
            .IsEmpty();
    }

    [Test]
    [Arguments("on conflict (id) ignore")]
    [Arguments("on conflict (i.id) update { name = name }")]
    [Arguments("on conflict (i.id) update { i.stock = shelf + 1 }")]
    [Arguments("on conflict (i.id) update { i.stock = i.stock + shelf }")]
    [Arguments("on conflict (i.id) update { i.name = i.name } returning name")]
    public async Task A_member_written_without_the_alias_is_refused_in_the_clause(string clause)
    {
        var unit = $"mutation m({Parameters}) {{ {InsertItem} {clause} }}";

        await Assert.That(Run(unit)).IsNotEmpty();
        await Assert.That(Generated(unit)).DoesNotContain(" M(");
    }

    [Test]
    [Arguments("i.stock = stock + 1", "ORM072", "write 'i.stock' for the member")]
    [Arguments("i.stock += 1 i.note = name == name ? name : code", "ORM070", "")]
    public async Task A_parameter_named_as_a_member_is_not_read_for_it_in_the_update(
        string assignments,
        string id,
        string advice
    )
    {
        var unit =
            $"mutation m({Parameters}) {{ {InsertItem} on conflict (i.id) update {{ {assignments} }} }}";

        var diagnostics = Run(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(id);
        await Assert.That(diagnostics[0]).Contains(advice);
        await Assert.That(Generated(unit)).DoesNotContain(" M(");
    }

    [Test]
    [Arguments("excluded")]
    [Arguments("old")]
    [Arguments("session")]
    [Arguments("statement")]
    [Arguments("writer")]
    [Arguments("reader")]
    [Arguments("result")]
    [Arguments("row")]
    [Arguments("command")]
    [Arguments("query")]
    [Arguments("parameters")]
    [Arguments("connection")]
    [Arguments("transaction")]
    [Arguments("dialect")]
    [Arguments("value")]
    [Arguments("sql")]
    [Arguments("p1")]
    [Arguments("global")]
    [Arguments("var")]
    [Arguments("await")]
    public async Task A_name_of_the_generator_is_a_parameter_of_an_upsert(string name)
    {
        var source = $$"""
            mutation direct({{Parameters}}, {{name}}: Int) { {{InsertItem}} on conflict (i.id) update { i.stock = i.stock + {{name}} } returning i }
            mutation ignored({{Parameters}}, {{name}}: Int) { insert Item i { i.id = id i.code = code i.stock = {{name}} i.name = name i.owner = owner i.shelf = 1 } on conflict (i.id) ignore returning i.stock }
            group items {
              mutation bound({{Parameters}}, {{name}}: Int) { with w = (insert Owner o { o.id = {{name}} o.name = name } on conflict (o.id) update { o.name = name }) {{InsertItem}} on conflict (i.id) update { i.stock += {{name}} } }
            }
            """;

        await Assert.That(Run(source)).IsEmpty();
        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{source}", string.Empty))
            .IsEmpty();
    }

    [Test]
    [Arguments("excluded")]
    [Arguments("old")]
    [Arguments("statement")]
    [Arguments("session")]
    public async Task A_name_of_the_generator_is_a_binding_before_an_upsert(string name)
    {
        var source = $$"""
            mutation m({{Parameters}}) { atomic { with {{name}} = (insert Owner o { o.id = owner o.name = name } on conflict (o.id) update { o.name = name }) insert Item i { i.id = id i.code = code i.stock = stock i.name = name i.owner = {{name}} i.shelf = 1 } on conflict (i.id) update { i.stock += {{name}} } returning i.stock } }
            """;

        await Assert.That(Run(source)).IsEmpty();
        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{source}", string.Empty))
            .IsEmpty();
    }

    // The database names the proposed row 'excluded' in an update only.
    [Test]
    public async Task Only_a_row_that_is_updated_cannot_be_called_excluded()
    {
        var unit =
            "mutation m(id: Int) { insert Owner excluded { excluded.id = id excluded.name = \"a\" } on conflict (excluded.id)";

        await Assert.That(Run($"{unit} ignore }}")).IsEmpty();

        await Assert
            .That(Run($"{unit} update {{ excluded.name = \"b\" }} }}").Single())
            .StartsWith("ORM093 ");
    }

    [Test]
    [Arguments("on conflict ignore")]
    [Arguments("on conflict ignore returning i")]
    [Arguments("on conflict ignore returning i.id")]
    [Arguments("on conflict ignore returning { i.id, i.note }")]
    public async Task Ignore_needs_no_target(string clause)
    {
        await Assert.That(Diagnostics(clause)).IsEmpty();
    }

    [Test]
    public async Task Ignore_without_a_target_leaves_any_row_that_conflicts()
    {
        var source = $$"""
            mutation whole({{Parameters}}) { {{InsertItem}} on conflict ignore }
            mutation key({{Parameters}}) { {{InsertItem}} on conflict ignore returning i.id }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("ValueTask<Item?> Whole(");
        await Assert.That(generated).Contains("ValueTask<int?> Key(");
        await Assert.That(generated).Contains("ON CONFLICT DO NOTHING RETURNING \"id\"");

        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{source}", string.Empty))
            .IsEmpty();
    }

    [Test]
    [Arguments("on conflict update { i.name = name }")]
    [Arguments("on conflict update { i.name = name } returning i")]
    [Arguments("on conflict update { }")]
    public async Task An_update_without_a_target_is_refused_with_why(string clause)
    {
        var diagnostics = Diagnostics(clause);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM513 ");
        await Assert.That(diagnostics[0]).Contains("more than one key");
    }

    [Test]
    [Arguments("on conflict where i.stock > 0 ignore")]
    [Arguments("on conflict ignore where i.stock > 0")]
    public async Task A_condition_without_a_target_is_refused(string clause)
    {
        var diagnostics = Diagnostics(clause);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM093 ");
        await Assert.That(diagnostics[0]).Contains("condition");
    }

    [Test]
    public async Task Ignore_without_a_target_is_decided_as_with_one()
    {
        var lone = Diagnostics("on conflict ignore returning i.note");

        var bound = Run(
            $"mutation m({Parameters}) {{ with a = ({InsertItem} on conflict ignore) {InsertItem} }}"
        );

        await Assert.That(lone.Select(x => x.Split(' ')[0])).IsEquivalentTo(["ORM093"]);
        await Assert.That(bound.Select(x => x.Split(' ')[0])).IsEquivalentTo(["ORM092"]);
    }

    // The diagnostics of an insert of Item followed by the clause.
    private static string[] Diagnostics(string clause) =>
        Run($"mutation m({Parameters}) {{ {InsertItem} {clause} }}");

    private static string[] Run(string unit) =>
        [
            .. Driver(unit)
                .Diagnostics.Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];

    private static string Generated(string unit) =>
        string.Join("\n", Driver(unit).GeneratedTrees.Select(x => x.ToString()));

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Driver(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", $"{Schema}\n{unit}"))
            .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Test"))
            .GetRunResult();
}
