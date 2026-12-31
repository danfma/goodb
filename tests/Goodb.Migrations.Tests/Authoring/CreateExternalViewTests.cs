namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of an <c>external view</c> (099).</summary>
public class CreateExternalViewTests
{
    private const string Sales = """
        module sales

        entity Shop {
          id: Int @primary
          name: String
        }

        entity Sale {
          id: Int @primary
          shop: Shop
          amount: Int
        }

        """;

    private const string External =
        Sales
        + "@table(\"revenue_v\") external view Revenue { shop: Shop; total: Int @column(\"sum\"); note: String? }";

    private const string Entity =
        Sales
        + "@table(\"revenue_v\") external entity Revenue { shop: Shop; total: Int @column(\"sum\") @primary; note: String? }";

    private const string Managed =
        Sales
        + "@table(\"revenue_v\") view Revenue { from s in Sale select { s.shop; total = s.amount } }";

    private const string Whole = """
        module sales

        external @table("revenue_v") view Revenue {
          total: Int @column("sum")
          note: String?
          shop: Shop
        }

        """;

    private const string SeatOfTwoMembers =
        "module m; external entity Seat { code: Int; hall: Int; rules { primary(hall, code) } } ";

    [Test]
    public async Task A_new_one_is_declared_whole_after_what_it_refers_to()
    {
        var text = Schemas.Created([], External);

        await Assert.That(text).EndsWith(Whole["module sales\n".Length..]);
        await Assert.That(Schemas.Created([text], External)).IsEmpty();
    }

    [Test]
    [Arguments(External)]
    [Arguments(Entity)]
    [Arguments(Managed)]
    public async Task What_comes_to_it_is_its_declaration_alone(string before)
    {
        var first = Schemas.Created([], before);
        var changed = External.Replace("note", "remark");

        var second = Schemas.Created([first], changed);

        await Assert.That(second).IsEqualTo(Whole.Replace("note", "remark"));
        await Assert.That(Schemas.Created([first, second], changed)).IsEmpty();
    }

    [Test]
    public async Task An_external_entity_takes_its_place_without_a_drop()
    {
        var first = Schemas.Created([], External);
        var second = Schemas.Created([first], Entity);

        await Assert.That(second).Contains("external @table(\"revenue_v\") entity Revenue {");
        await Assert.That(second).DoesNotContain("drop");
        await Assert.That(Schemas.Created([first, second], Entity)).IsEmpty();
    }

    [Test]
    public async Task One_that_the_project_takes_is_adopted_with_its_query()
    {
        var first = Schemas.Created([], External);
        var second = Schemas.Created([first], Managed);

        await Assert
            .That(second)
            .IsEqualTo(
                "module sales\n\nadopt @table(\"revenue_v\") view Revenue {\n  from s in Sale select { s.shop; total = s.amount }\n}\n"
            );

        await Assert.That(Schemas.Created([first, second], Managed)).IsEmpty();
    }

    // Its rows are not given up without a word: the file stops until somebody says so, and what it then says is read.
    [Test]
    public async Task A_table_of_the_project_is_not_dropped_for_it()
    {
        var before = Sales + "@table(\"revenue_v\") entity Revenue { id: Int @primary }";
        var first = Schemas.Created([], before);

        var second = Schemas.Created([first], External);

        await Assert.That(second).Contains("todo").And.Contains("write 'drop entity Revenue'");
        await Assert.That(second).DoesNotContain("keep entity");

        var decided = "module sales\n\ndrop entity Revenue\n" + Whole["module sales\n".Length..];

        await Assert.That(Schemas.Created([first, decided], External)).IsEmpty();
    }

    [Test]
    public async Task One_that_left_is_forgotten()
    {
        var first = Schemas.Created([], External);

        await Assert
            .That(Schemas.Created([first], Sales))
            .IsEqualTo("module sales\n\ndrop view Revenue\n");
    }

    [Test]
    public async Task A_view_that_reads_it_comes_after_it()
    {
        var text = Schemas.Created(
            [],
            Sales
                + "view Large { from r in Revenue select { r.total } }\nexternal view Revenue { total: Int }"
        );

        await Assert
            .That(text.IndexOf("create view Large", StringComparison.Ordinal))
            .IsGreaterThan(text.IndexOf("external view Revenue", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_module_of_external_views_alone_is_created()
    {
        var text = Schemas.Created([], "module reports\nexternal view Total { amount: Int }");

        await Assert
            .That(text)
            .Contains("create module reports")
            .And.Contains("external view Total");
    }

    // 260: an external entity that another refers to, with another key, is declared right before the 'declare'. One
    // that is an external view now is declared as that, after what refers to it has let go of it.
    [Test]
    [Arguments("")]
    [Arguments("view Held { from t in Ticket select { t.seat_code } } ")]
    public async Task An_external_entity_with_another_key_is_an_external_view_in_the_same_file(
        string view
    )
    {
        const string before =
            "module m; external entity Seat { code: Int @primary; hall: Int } "
            + "entity Ticket { id: Int @primary; seat: Seat }";

        var after =
            "module m; external view Seat { code: Int; hall: Int } "
            + "entity Ticket { id: Int @primary; seat_code: Int? } "
            + view;

        var first = Schemas.Created([], before);
        var second = Schemas.Created([first], after);

        await Assert.That(second).Contains("external view Seat {");
        await Assert.That(second).DoesNotContain("drop entity Seat");
        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    [Test]
    public async Task A_view_reads_a_reference_to_an_external_entity_that_takes_another_key()
    {
        const string read =
            "entity Ticket { id: Int @primary; seat: Seat } "
            + "view Held { from t in Ticket select { t.id; t.seat } }";

        const string before =
            "module m; external entity Seat { code: Int @primary; hall: Int } " + read;

        const string after =
            "module m; external entity Seat { code: Int; hall: Int; rules { primary(hall, code) } } "
            + read;

        var first = Schemas.Created([], before);
        var second = Schemas.Created([first], after).Replace("  todo", "");

        await Assert.That(second).Contains("external entity Seat {").And.Contains("declare {");
        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    [Test]
    public async Task A_view_reads_an_external_entity_that_takes_another_key()
    {
        const string read = "view Halls { from s in Seat select { s.hall } }";

        const string before =
            "module m; external entity Seat { code: Int @primary; hall: Int } " + read;

        const string after =
            "module m; external entity Seat { code: Int; hall: Int; rules { primary(hall, code) } } "
            + read;

        var first = Schemas.Created([], before);
        var second = Schemas.Created([first], after);

        await Assert.That(second).Contains("external entity Seat {");
        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    // 260 and 099 in one file: a key that the 'declare' follows, beside an external view where an entity was.
    [Test]
    public async Task A_new_key_and_an_external_view_that_takes_a_place_are_one_file()
    {
        const string rest =
            "entity Ticket { id: Int @primary; seat: Seat } "
            + "view Held { from t in Ticket select { t.id; t.seat } } "
            + "view Sums { from r in Revenue select { r.total } }";

        const string before =
            "module m; external entity Seat { code: Int @primary; hall: Int } "
            + "external entity Revenue { id: Int @primary; total: Int } "
            + rest;

        const string after =
            "module m; external entity Seat { code: Int; hall: Int; rules { primary(hall, code) } } "
            + "external view Revenue { total: Int } "
            + rest;

        var first = Schemas.Created([], before);
        var second = Schemas.Created([first], after).Replace("  todo", "");

        await Assert
            .That(second)
            .Contains("external view Revenue {")
            .And.Contains("external entity Seat {")
            .And.DoesNotContain("drop entity Revenue");

        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    // 273 and 099 in one file: what leaves goes before the new key of what it refers to, save where a view has its name.
    [Test]
    public async Task A_table_that_an_external_view_takes_is_not_kept_for_a_new_key_either()
    {
        var first = Schemas.Created([], OverSeat("entity Row"));

        var second = Schemas.Created(
            [first],
            SeatOfTwoMembers + "external view Row { id: Int; seat_code: Int }"
        );

        await Assert
            .That(second)
            .Contains("external entity Seat {")
            .And.Contains("write 'drop entity Row'")
            .And.DoesNotContain("keep entity Row");
    }

    [Test]
    public async Task An_external_entity_that_a_view_replaces_is_not_dropped_for_a_new_key_either()
    {
        const string after = SeatOfTwoMembers + "external view Row { id: Int; seat_code: Int }";

        var first = Schemas.Created([], OverSeat("external entity Row"));
        var second = Schemas.Created([first], after);

        await Assert
            .That(second)
            .Contains("external view Row {")
            .And.DoesNotContain("drop entity Row");

        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    private static string OverSeat(string row) =>
        $"module m; external entity Seat {{ code: Int @primary }} {row} {{ id: Int @primary; seat: Seat }}";
}
