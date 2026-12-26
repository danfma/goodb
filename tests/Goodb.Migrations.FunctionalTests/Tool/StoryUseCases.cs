namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>The stories of specs/031 with the tool, a real project and a real database.</summary>
[NotInParallel]
public sealed class StoryUseCases
{
    private const string Shop = """
        module shop;

        entity Customer {
          id: Int @primary;
          mail: String @unique;
          notes: String?;
          fax: String?;
        }
        """;

    private const string Orders = """
        module shop;

        entity Customer {
          id: Int @primary;
          mail: String @unique;
          phone: String;
        }

        entity Order {
          id: Int @primary;
          customer: Customer;
        }
        """;

    private const string Notes = """
        module shop;

        entity Customer {
          id: Int @primary;
          email: String @unique;
          phone: String;
        }

        entity Order {
          id: Int @primary;
          customer: Customer;
        }

        entity Note {
          id: Int @primary;
          customer: Customer;
          text: String;
        }
        """;

    private const string WithCoupons = """
        module shop;

        entity Coupon {
          id: Int @primary;
        }

        entity Order {
          id: Int @primary;
          coupon: Coupon?;
        }
        """;

    private const string WithoutCoupons = """
        module shop;

        entity Order {
          id: Int @primary;
        }
        """;

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task Apply_says_the_rows_of_each_data_statement(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var ana = new ProjectRun(solution, database);
        await ana.RunAsync("create", "--name", "create_shop");

        var created = ana.Migration("0001_create_shop.goml").TrimEnd().Split('\n').Length;

        ana.Write(
            "0001_create_shop.goml",
            ana.Migration("0001_create_shop.goml").TrimEnd()
                + "\ninsert Customer c { c.id = 1 c.mail = \"a@shop\" }"
                + "\ndelete Customer c where c.id == 2;\n"
        );

        await ana.RunAsync("lock");
        var applied = await ana.ApplyAsync();

        await Assert
            .That(applied.Output)
            .Contains($"0001_create_shop.goml({created + 1}): 1 row(s)")
            .And.Contains($"0001_create_shop.goml({created + 2}): 0 row(s)");
    }

    // Story 1, "A first migration, and a second", and story 2, "A rename with data moved", which goes on from it.
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_first_migration_a_second_and_a_rename_with_data_moved(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Shop);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var ana = new ProjectRun(solution, database);
        var customer = database.Table("shop", "customer");

        await ana.RunAsync("create", "--name", "create_shop");

        await Assert
            .That(ana.Migration("0001_create_shop.goml"))
            .Contains("create entity Customer {");

        var first = await ana.ApplyAsync();
        await Assert.That(first.Output).Contains("Applied: 0001_create_shop");

        await database.ExecuteAsync(
            $"INSERT INTO {customer} (id, mail, notes, fax) VALUES (1, 'a@shop', 'calls late', '123')"
        );

        ana.Schema(Orders);
        var created = await ana.RunAsync("create", "--name", "orders");

        await Assert.That(created.Error).Contains("ORM237").Because(created.Transcript);

        var orders = ana.Migration("0002_orders.goml");
        await Assert.That(orders).Contains("add phone: String = todo;");
        await Assert.That(orders).Contains("keep notes;");
        await Assert.That(orders).Contains("keep fax;");

        var undecided = await ana.GoodbAsync("apply", "-c", database.ConnectionString);
        await Assert.That(undecided.ExitCode).IsEqualTo(1).Because(undecided.Transcript);
        await Assert.That(undecided.Error).Contains("ORM237");

        ana.Edit("0002_orders.goml", "= todo", "= \"\"");
        ana.Edit("0002_orders.goml", "keep fax;", "drop fax;");

        var stale = await ana.StatusAsync();
        await Assert.That(stale.Error).Contains("warning ORM235").Because(stale.Transcript);
        await ana.RunAsync("lock");

        var unallowed = await ana.GoodbAsync("apply", "-c", database.ConnectionString);
        await Assert.That(unallowed.ExitCode).IsEqualTo(1).Because(unallowed.Transcript);
        await Assert.That(unallowed.Error).Contains("ORM245").And.Contains("fax");

        await ana.ApplyAsync("--allow-destructive");

        await Assert
            .That(await database.RowsAsync($"SELECT id, mail, phone, notes FROM {customer}"))
            .IsEquivalentTo(["1|a@shop||calls late"]);

        var done = await ana.StatusAsync("--check");
        await Assert.That(done.Output).Contains("State: UpToDate").Because(done.Transcript);
        await Assert.That(done.Output).Contains("column notes of shop.Customer");
        await Assert.That(done.Error).DoesNotContain("ORM235");

        ana.Schema(Notes);
        await ana.RunAsync("create", "--name", "notes");

        var proposed = ana.Migration("0003_notes.goml");
        await Assert.That(proposed).Contains("add email: String? @unique;");
        await Assert.That(proposed).Contains("keep mail;");

        ana.Write(
            "0003_notes.goml",
            """
            module shop;

            create entity Note {
              id: Int @primary;
              customer: Customer;
              text: String;
            }

            alter entity Customer {
              rename mail to email;
            }

            postgres::sql {
              INSERT INTO shop.note (id, customer_id, text)
              SELECT id, id, notes FROM shop.customer WHERE notes IS NOT NULL;
            }
            sqlite::sql {
              INSERT INTO "shop.note" (id, customer_id, text)
              SELECT id, id, notes FROM "shop.customer" WHERE notes IS NOT NULL;
            }
            """
        );

        await ana.RunAsync("lock");
        await ana.ApplyAsync();

        await Assert
            .That(
                await database.RowsAsync(
                    $"SELECT c.email, c.notes, n.text FROM {customer} c "
                        + $"JOIN {database.Table("shop", "note")} n ON n.customer_id = c.id"
                )
            )
            .IsEquivalentTo(["a@shop|calls late|calls late"]);

        if (!database.IsSqlite)
        {
            await Assert
                .That(
                    await database.RowsAsync(
                        "SELECT conname FROM pg_constraint WHERE conrelid = 'shop.customer'::regclass "
                            + "AND contype = 'u'"
                    )
                )
                .IsEquivalentTo(["customer_email_key"]);
        }

        await ana.RunAsync("create", "--empty", "--name", "drop_notes");

        await Assert.That(ana.Migration("0004_drop_notes.goml")).IsEqualTo("module shop;\n");

        ana.Write("0004_drop_notes.goml", "module shop;\nalter entity Customer { drop notes; }\n");
        await ana.RunAsync("lock");
        await ana.ApplyAsync("--allow-destructive");

        var last = await ana.StatusAsync("--check");
        await Assert.That(last.Output).Contains("State: UpToDate").Because(last.Transcript);
        await Assert.That(last.Output).DoesNotContain("notes of");
    }

    // Story 4, "A reference that is kept, and comes back".
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_reference_that_is_kept_and_comes_back(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", WithCoupons);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var elena = new ProjectRun(solution, database);
        var order = database.Table("shop", "order");
        var coupon = database.Table("shop", "coupon");

        await elena.RunAsync("create", "--name", "create_shop");
        await elena.ApplyAsync();
        await database.ExecuteAsync($"INSERT INTO {coupon} (id) VALUES (1)");
        await database.ExecuteAsync($"INSERT INTO {coupon} (id) VALUES (2)");
        await database.ExecuteAsync($"INSERT INTO {order} (id, coupon_id) VALUES (10, 1)");
        await database.ExecuteAsync($"INSERT INTO {order} (id, coupon_id) VALUES (11, 2)");

        elena.Schema(WithoutCoupons);
        await elena.RunAsync("create", "--name", "no_coupons");

        var kept = elena.Migration("0002_no_coupons.goml");
        await Assert.That(kept).Contains("keep coupon;").And.Contains("keep entity Coupon;");

        // On SQLite too without a rebuild, so it can be scripted.
        await elena.RunAsync("script", "--provider", provider, "--from", "2");
        await elena.ApplyAsync();
        await database.ExecuteAsync($"DELETE FROM {coupon} WHERE id = 2");

        elena.Schema(WithCoupons);
        await elena.RunAsync("create", "--name", "coupons_back");

        var back = elena.Migration("0003_coupons_back.goml");
        await Assert
            .That(back)
            .Contains("restore entity Coupon;")
            .And.Contains("restore coupon: Coupon?;");

        var refused = await elena.GoodbAsync("apply", "-c", database.ConnectionString);
        await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
        await Assert.That(refused.Error).Contains("ORM244").And.Contains("SELECT child.*");

        if (database.IsSqlite)
        {
            var unscripted = await elena.GoodbAsync(
                "script",
                "--provider",
                provider,
                "--from",
                "3"
            );
            await Assert.That(unscripted.ExitCode).IsEqualTo(1).Because(unscripted.Transcript);
            await Assert.That(unscripted.Error).Contains("ORM243");
            await Assert.That(unscripted.Output).IsEmpty();
        }

        elena.Edit(
            "0003_coupons_back.goml",
            "restore entity Coupon;",
            """
            restore entity Coupon;

            postgres::sql { UPDATE shop."order" SET coupon_id = NULL WHERE coupon_id = 2; }
            sqlite::sql { UPDATE "shop.order" SET coupon_id = NULL WHERE coupon_id = 2; }
            """
        );

        await elena.RunAsync("lock");
        await elena.ApplyAsync();

        await Assert
            .That(await database.RowsAsync($"SELECT id, coupon_id FROM {order} ORDER BY id"))
            .IsEquivalentTo(["10|1", "11|null"]);

        var status = await elena.StatusAsync("--check");
        await Assert.That(status.Output).Contains("State: UpToDate").Because(status.Transcript);
        await Assert.That(status.Output).DoesNotContain("Kept");
    }
}
