namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// The commands of the tool over columns of other types than their members (044), one of them of an extension that the
/// schema declares in a schema of its own (043).
/// </summary>
[NotInParallel]
public sealed class ColumnTypeUseCases
{
    private const string Keys = """
        module crm;

        entity Account {
          id: Uuid @primary @postgres::column_type("varchar(36)");
        }

        entity Note {
          id: Int @primary;
          account: Account;
        }
        """;

    private const string Mails = """
        module crm;

        postgres::extension citext @schema("ext");

        entity Account {
          id: Uuid @primary @postgres::column_type("varchar(36)");
          email: String? @unique @postgres::column_type("ext.citext");
        }

        entity Note {
          id: Int @primary;
          account: Account;
        }
        """;

    private const string Columns = """
        SELECT c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
        FROM pg_attribute a
        JOIN pg_class c ON c.oid = a.attrelid
        WHERE c.relnamespace = 'crm'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY 1
        """;

    private static readonly string[] Expected =
    [
        "account.email ext.citext",
        "account.id character varying(36)",
        "note.account_id character varying(36)",
        "note.id integer",
    ];

    [Test]
    public async Task Create_apply_script_baseline_and_status_take_the_type_of_an_extension()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Keys);
        await using var applied = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        await using var scripted = await ToolDatabase.CreateAsync(ToolDatabase.PostgreSql);
        var ana = new ProjectRun(solution, applied);
        var bia = new ProjectRun(solution, scripted);

        await ana.RunAsync("create", "--name", "create_crm");
        await ana.ApplyAsync();

        ana.Schema(Mails);
        await ana.RunAsync("create", "--name", "mails");

        var mails = ana.Migration("0002_mails.goml");

        await Assert
            .That(mails.IndexOf("create postgres::extension citext", StringComparison.Ordinal))
            .IsGreaterThanOrEqualTo(0)
            .And.IsLessThan(mails.IndexOf("ext.citext", StringComparison.Ordinal));

        await ana.ApplyAsync();

        await Assert.That(await applied.RowsAsync(Columns)).IsEquivalentTo(Expected);

        var there = await ana.StatusAsync("--check");
        await Assert.That(there.Output).Contains("State: UpToDate").Because(there.Transcript);

        // Both migrations at once, on a database that has neither.
        var script = await ana.RunAsync("script", "--provider", ToolDatabase.PostgreSql);
        await Assert.That(await scripted.RunWithPsqlAsync(script.Output)).DoesNotContain("ERROR");
        await Assert.That(await scripted.RowsAsync(Columns)).IsEquivalentTo(Expected);

        var ran = await bia.StatusAsync("--check");
        await Assert.That(ran.Output).Contains("State: UpToDate").Because(ran.Transcript);

        // The same tables without a record, as a database that another tool made.
        await scripted.ExecuteAsync("DROP SCHEMA goodb CASCADE");
        await bia.RunAsync("baseline", "--through", "2", "--connection", scripted.ConnectionString);

        var recorded = await bia.StatusAsync("--check");
        await Assert.That(recorded.Output).Contains("State: UpToDate").Because(recorded.Transcript);
        await Assert.That((await bia.ApplyAsync()).Output).DoesNotContain("Applied: 0");
        await Assert.That(await scripted.RowsAsync(Columns)).IsEquivalentTo(Expected);

        await TheUniqueIgnoresCaseAsync(applied);
    }

    // The index takes the operators of the type wherever it is; a statement finds them only through the search path.
    private static async Task TheUniqueIgnoresCaseAsync(ToolDatabase database)
    {
        const string Insert = "INSERT INTO crm.account (id, email) VALUES";

        const string Found = "SELECT count(*) FROM crm.account WHERE email = 'ANA@CRM'::ext.citext";

        await database.ExecuteAsync(
            $"{Insert} ('0a000000-0000-4000-8000-00000000000a', 'ana@crm')"
        );

        await Assert
            .That(() =>
                database.ExecuteAsync(
                    $"{Insert} ('0b000000-0000-4000-8000-00000000000b', 'Ana@CRM')"
                )
            )
            .Throws<Npgsql.PostgresException>();

        await Assert.That(await database.RowsAsync(Found)).IsEquivalentTo(["0"]);

        await Assert
            .That(await database.RowsAsync($"SET search_path = public, ext; {Found}"))
            .IsEquivalentTo(["1"]);
    }
}
