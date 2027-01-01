namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a <c>view</c> (099).</summary>
public class CreateViewTests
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
          status: String
        }
        """;

    private const string Paid = """

        view PaidSale {
          from s in Sale
          where s.status == "paid"
          select {
            s.shop
            s.amount
          }
        }
        """;

    [Test]
    public async Task A_new_view_is_written_whole_after_what_it_reads()
    {
        var text = Schemas.Created([], Sales + Paid);

        await Assert
            .That(text)
            .EndsWith(
                """

                create view PaidSale {
                  from s in Sale
                  where s.status == "paid"
                  select {
                    s.shop
                    s.amount
                  }
                }

                """
            );
    }

    [Test]
    public async Task One_that_reads_another_comes_after_it()
    {
        var text = Schemas.Created(
            [],
            Sales
                + "\nview Big { from p in PaidSale where p.amount > 10 select { p.amount } }"
                + Paid
        );

        await Assert
            .That(text.IndexOf("view Big", StringComparison.Ordinal))
            .IsGreaterThan(text.IndexOf("view PaidSale", StringComparison.Ordinal));
    }

    [Test]
    public async Task Another_layout_is_no_change()
    {
        var before = Schemas.Created([], Sales + Paid);

        var text = Schemas.Created(
            [before],
            Sales
                + "\nview PaidSale { from s in Sale where s.status == \"paid\" select { s.shop; s.amount } }"
        );

        await Assert.That(text).IsEmpty();
    }

    [Test]
    [Arguments("view PaidSale { from s in Sale select { s.shop; s.amount } }")]
    [Arguments(
        "@table(\"paid\") view PaidSale { from s in Sale where s.status == \"paid\" select { s.shop; s.amount } }"
    )]
    public async Task One_that_says_something_else_is_altered_whole(string view)
    {
        var before = Schemas.Created([], Sales + Paid);
        var text = Schemas.Created([before], Sales + "\n" + view);

        await Assert.That(text).StartsWith("module sales\n\nalter ");
        await Assert.That(text).Contains("view PaidSale {\n  from s in Sale");
        await Assert.That(Schemas.Created([before, text], Sales + "\n" + view)).IsEmpty();
    }

    [Test]
    public async Task One_that_keeps_its_rows_is_written_with_its_annotation_and_its_rules()
    {
        const string kept =
            "\n@materialized @table(\"paid\")\nview PaidSale {\n  from s in Sale\n  select { s.shop; s.amount }\n\n  rules { index(amount desc) }\n}";

        var before = Schemas.Created([], Sales + Paid);
        var text = Schemas.Created([before], Sales + kept);
        var other = kept.Replace(" desc", "", StringComparison.Ordinal);
        var plain = kept.Replace("@materialized ", "", StringComparison.Ordinal)
            .Replace("\n\n  rules { index(amount desc) }", "", StringComparison.Ordinal);

        await Assert
            .That(text)
            .IsEqualTo(
                "module sales\n\nalter @materialized @table(\"paid\") view PaidSale {\n  from s in Sale\n  select { s.shop; s.amount }\n\n  rules { index(amount desc) }\n}\n"
            );

        await Assert.That(Schemas.Created([before, text], Sales + kept)).IsEmpty();

        await Assert
            .That(Schemas.Created([before, text], Sales + other))
            .Contains("rules { index(amount) }");

        await Assert
            .That(Schemas.Created([before, text], Sales + plain))
            .StartsWith("module sales\n\nalter @table(\"paid\") view PaidSale {");
    }

    [Test]
    public async Task A_text_over_two_lines_keeps_its_lines()
    {
        const string View =
            "\nview Odd {\n      from s in Sale\n      where s.status == \"a\n        b\"\n      select { s.id }\n}";

        var text = Schemas.Created([], Sales + View);

        await Assert.That(text).Contains("\"a\n        b\"");
        await Assert.That(Schemas.Created([text], Sales + View)).IsEmpty();
    }

    [Test]
    public async Task One_that_left_is_dropped()
    {
        var before = Schemas.Created([], Sales + Paid);

        await Assert
            .That(Schemas.Created([before], Sales))
            .IsEqualTo("module sales\n\ndrop view PaidSale\n");
    }

    [Test]
    public async Task A_module_of_views_alone_is_created()
    {
        var text = Schemas.Created(
            [],
            Sales,
            "module reports\nview Total { from s in sales.Sale select { s.amount } }"
        );

        await Assert.That(text).Contains("create module reports");

        await Assert
            .That(text)
            .Contains("create view Total {\n  from s in sales.Sale select { s.amount }\n}");
    }

    [Test]
    public async Task A_member_that_a_view_reads_goes_in_the_file_that_alters_the_view()
    {
        var before = Schemas.Created([], Sales + Paid);

        var text = Schemas.Created(
            [before],
            Sales.Replace("  status: String\n", "", StringComparison.Ordinal)
                + "\nview PaidSale { from s in Sale select { s.shop; s.amount } }"
        );

        await Assert.That(text).Contains("status");
        await Assert.That(text).Contains("alter view PaidSale {");
    }

    // Feature 120: a file that a database ran keeps the 'on' that says the relation again, and no error stops it.
    [Test]
    public async Task A_view_whose_join_follows_the_reference_now_is_altered_once()
    {
        const string tables =
            "module sales\nentity Shop { id: Int @primary; name: String }\n"
            + "entity Sale { id: Int @primary; shop: Shop }\n";

        const string converted =
            tables + "view Sold { from s in Sale join h in s.shop select { s.id; h.name } }";

        var before =
            "create module sales\n\n"
            + "create entity Shop { id: Int @primary; name: String }\n"
            + "create entity Sale { id: Int @primary; shop: Shop }\n"
            + "create view Sold { from s in Sale join h in Shop on h.id == s.shop.id select { s.id; h.name } }\n";

        var text = Schemas.Created([before], converted);

        await Assert.That(text).Contains("alter view Sold {");
        await Assert.That(text).Contains("join h in s.shop");
        await Assert.That(text).DoesNotContain("drop");
    }
}
