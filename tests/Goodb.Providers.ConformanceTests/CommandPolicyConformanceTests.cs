using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Purge;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Feature 069: a policy of a role for one command.
public sealed class CommandPolicyConformanceTests
{
    private const string Refusal = "has a policy, and the session holds no";

    private const string Select = "select";

    private const string Insert = "insert";

    private const string Update = "update";

    private const string Delete = "delete";

    private static readonly Guid North = PurgeDatabase.North;

    private static readonly string[] Commands = [Select, Insert, Update, Delete];

    private static readonly string[] Janitor = ["purge_janitor"];

    private static readonly (string Command, PolicyCommands Commands)[] Single =
    [
        (Select, PolicyCommands.Select),
        (Insert, PolicyCommands.Insert),
        (Update, PolicyCommands.Update),
        (Delete, PolicyCommands.Delete),
    ];

    // What each statement needs on the table of the notes, and whether it did something.
    private static readonly Dictionary<
        string,
        (string[] Needs, Func<ISession, Task<bool>> Run)
    > Statements = new()
    {
        ["query"] = ([Select], async x => await x.PurgeNotes().AnyAsync()),
        ["get"] = ([Select], async x => await x.GetAsync(new NoteKey(101)) is not null),
        ["several results"] = ([Select], async x => (await x.PurgeSummary()).Notes > 0),
        ["lock to delete"] = (
            [Select, Update],
            async x => await LockedAsync(x, x.PurgeLockedNotes())
        ),
        ["lock to read"] = (
            [Select, Update],
            async x => await LockedAsync(x, x.PurgeSharedNotes())
        ),
        ["join"] = ([Select], async x => await x.PurgeFiledNotes().AnyAsync()),
        ["lock of one table of a join"] = (
            [Select, Update],
            async x => await LockedAsync(x, x.PurgeLockedFiledNotes())
        ),
        ["insert"] = ([Insert, Select], async x => (await x.PurgeAdd(2, North, "new")).Id == 2),
        ["insert from a list"] = (
            [Insert],
            async x => await x.PurgeAddAll([new NewNote(2, North, "new")]) == 1
        ),
        ["insert from a list returning"] = (
            [Insert, Select],
            async x => (await x.PurgeAddAllReturning([new NewNote(2, North, "new")])).Single() == 2
        ),
        ["insert from a list on conflict update"] = (
            [Insert, Select, Update],
            async x => await x.PurgeSaveAll([new NewNote(101, North, "saved")]) == 1
        ),
        ["insert on conflict ignore"] = (
            [Insert, Select],
            async x => await x.PurgeAddOrIgnore(2, North) is not null
        ),
        ["insert on conflict update"] = (
            [Insert, Select, Update],
            async x => await x.PurgeAddOrChange(101, North) == 101
        ),
        ["update"] = ([Update, Select], async x => await x.PurgeChange(101) == 1),
        ["update returning"] = (
            [Update, Select],
            async x => await x.PurgeChangeReturning(101) is not null
        ),
        ["update reading another table"] = (
            [Update, Select],
            async x => await x.PurgeChangeFiled(101) == 1
        ),
        ["delete"] = ([Delete, Select], async x => await x.PurgeRemove(101) == 1),
        ["delete returning"] = (
            [Delete, Select],
            async x => await x.PurgeRemoveReturning(101) is not null
        ),
        ["delete in a unit of two statements"] = (
            [Delete, Select],
            async x => await x.PurgeLogAndRemove(1, 101) == 1
        ),
    };

    public static IEnumerable<string> StatementNames() => Statements.Keys;

    // The table of the specification, on the database itself and through Goodb: with each set of commands, a statement
    // acts exactly when the set holds what it needs. Goodb refuses it otherwise, and never lets it do nothing.
    [Test]
    [MethodDataSource(nameof(StatementNames))]
    public async Task A_statement_needs_exactly_the_commands_of_the_table(string name)
    {
        var (needs, run) = Statements[name];
        await using var database = await PurgeDatabase.CreateAsync();

        for (var set = 0; set < 1 << Commands.Length; set++)
        {
            var granted = Commands.Where((_, i) => (set & (1 << i)) != 0).ToList();
            var allowed = needs.All(granted.Contains);
            var login = await database.RoleAsync(granted.Select(x => "purge_" + x));
            var of = $"{name} with {string.Join("+", granted)}";

            await Assert.That(await ActsInPostgresAsync(login, run)).IsEqualTo(allowed).Because(of);

            var outcome = await OutcomeAsync(database.Factory(login), run);

            await Assert.That(outcome).IsEqualTo(allowed ? "acted" : "refused").Because(of);
        }
    }

    [Test]
    public async Task The_janitor_reads_and_deletes_every_tenant_and_writes_nothing()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var janitor = database.Factory(await database.RoleAsync(Janitor));
        await using var session = await janitor.OpenSessionAsync();

        await Assert.That(await session.PurgeNotes().CountAsync()).IsEqualTo(2);
        await Assert.That(await session.PurgeRemove(101)).IsEqualTo(1);

        await RefusedForAsync(async () => await session.PurgeChange(1), Update);
        await RefusedForAsync(async () => await session.PurgeAdd(2, North, "new"), Insert);
        await using (await session.BeginTransactionAsync())
        {
            await RefusedForAsync(
                async () => await session.PurgeLockedNotes().ToListAsync(),
                Update
            );
        }

        await Assert
            .That(await database.RowsAsOwnerAsync("SELECT id, body FROM purge.note"))
            .IsEquivalentTo(["1 north"]);
    }

    // No policy of any role adds a folder without the values: nothing is sent.
    [Test]
    public async Task A_command_that_no_policy_gives_is_refused_by_the_session()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var janitor = database.Factory(await database.RoleAsync(Janitor));
        await using var session = await janitor.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await RefusedForAsync(async () => await session.PurgeAddFolder(3, North, "new"), Insert);

        await Assert.That(await session.PurgeNotes().CountAsync()).IsEqualTo(2);
        await transaction.CommitAsync();
    }

    [Test]
    public async Task With_values_a_role_has_its_tenant_and_what_its_policies_add()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var janitor = database.Factory(await database.RoleAsync(Janitor));
        await using var session = await janitor.OpenSessionAsync(PurgeDatabase.ValuesOf(North));

        await Assert.That(await session.PurgeChange(1)).IsEqualTo(1);
        await Assert.That(await session.PurgeChange(101)).IsEqualTo(0);
        await Assert.That((await session.PurgeAdd(2, North, "new")).Id).IsEqualTo(2);
        await Assert.That(await session.PurgeRemove(101)).IsEqualTo(1);
    }

    [Test]
    public async Task A_policy_of_one_command_that_reads_a_value_has_to_be_given_it()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var auditor = database.Factory(await database.RoleAsync(["purge_auditor"]));
        await using var without = await auditor.OpenSessionAsync();

        await RefusedForAsync(async () => await without.PurgeNotes().ToListAsync(), Select);
        await without.DisposeAsync();

        await using var audit = await auditor.OpenSessionAsync(
            new PurgeSessionValues { TenantId = North, AuditTenant = PurgeDatabase.South }
        );

        await Assert.That(await audit.PurgeNotes().CountAsync()).IsEqualTo(2);
    }

    [Test]
    public async Task The_role_is_that_of_the_moment_also_after_set_role()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var login = await database.RoleAsync(Janitor, withInherit: "FALSE");
        var builder = new NpgsqlSlimDataSourceBuilder(login);
        builder.EnableArrays();
        await using var dataSource = builder.Build();
        await using var sessions = GoodbPostgres.CreateSessionFactory(dataSource);
        await using var session = await sessions.OpenSessionAsync();

        // The first command that it lacks is the one named.
        await RefusedForAsync(async () => await session.PurgeRemove(101), Select);
        await session.DisposeAsync();

        await using (var raw = await dataSource.OpenConnectionAsync())
        {
            await using var command = new NpgsqlCommand("SET ROLE purge_janitor", raw);
            await command.ExecuteNonQueryAsync();
        }

        await using var set = await sessions.OpenSessionAsync();

        await RefusedForAsync(async () => await set.PurgeChange(1), Update);
        await Assert.That(await set.PurgeRemove(101)).IsEqualTo(1);
    }

    [Test]
    public async Task Over_a_connection_of_the_application_a_refusal_leaves_its_transaction_usable()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        await using var connection = new NpgsqlConnection(await database.RoleAsync(Janitor));
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, transaction);

        await Assert.That(await session.PurgeRemove(101)).IsEqualTo(1);
        await RefusedForAsync(async () => await session.PurgeChange(1), Update);
        await RefusedForAsync(async () => await session.PurgeAddOrChange(2, North), Insert);
        await RefusedForAsync(async () => await session.PurgeLockedNotes().ToListAsync(), Update);
        await Assert.That(await session.PurgeNotes().CountAsync()).IsEqualTo(1);

        await transaction.CommitAsync();

        await Assert
            .That(await database.RowsAsOwnerAsync("SELECT id, body FROM purge.note"))
            .IsEquivalentTo(["1 north"]);
    }

    // Also where no row conflicts, which PostgreSQL would let through without an 'update' policy.
    [Test]
    public async Task An_upsert_needs_update_before_any_row_conflicts()
    {
        await using var database = await PurgeDatabase.CreateAsync();

        var login = await database.RoleAsync(["purge_insert", "purge_select"]);
        await using var session = await database.Factory(login).OpenSessionAsync();

        await RefusedForAsync(async () => await session.PurgeAddOrChange(2, North), Update);
    }

    [Test]
    public async Task A_statement_that_does_not_say_its_commands_needs_all_four()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var login = await database.RoleAsync(["purge_select", "purge_insert", "purge_update"]);
        await using var dataSource = GoodbPostgres.CreateDataSource(login);
        await using var session = await dataSource.OpenAsync();

        var statement = new SqlStatement("SELECT 1")
        {
            PolicedTables = [await NoteTableAsync(database)],
        };

        await Assert
            .That(async () => await session.ExecuteAsync(new AdmittedStatement(statement, [])))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Delete);

        await database.ExecuteAsOwnerAsync($"GRANT purge_delete TO \"{UserOf(login)}\"");

        await Assert
            .That(async () => await session.ExecuteAsync(new AdmittedStatement(statement, [])))
            .ThrowsNothing();
    }

    // The statements of a batch (053) run different commands on one table: each command is asked about.
    [Test]
    [Arguments("purge_select,purge_delete", Update)]
    [Arguments("purge_select,purge_update", Delete)]
    [Arguments("purge_update,purge_delete", Select)]
    public async Task A_batch_is_asked_about_every_command_of_a_table(
        string granted,
        string lacking
    )
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var sessions = database.Factory(await database.RoleAsync(granted.Split(',')));
        await using var session = await sessions.OpenSessionAsync();

        await RefusedForAsync(async () => await session.PurgeRemoveAndChange(101, 1), lacking);

        await Assert.That(await NotesAsync(database)).IsEqualTo("1 north,101 south");
    }

    [Test]
    public async Task A_batch_with_every_command_runs()
    {
        await using var database = await PurgeDatabase.CreateAsync();

        var sessions = database.Factory(
            await database.RoleAsync(["purge_select", "purge_update", "purge_delete"])
        );

        await using var session = await sessions.OpenSessionAsync();

        await Assert.That(await session.PurgeRemoveAndChange(101, 1)).IsEqualTo(1);
        await Assert.That(await NotesAsync(database)).IsEqualTo("1 changed");
    }

    [Test]
    public async Task A_refused_batch_leaves_a_transaction_of_the_application_usable()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        await using var connection = new NpgsqlConnection(await database.RoleAsync(Janitor));
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, transaction);

        await RefusedForAsync(async () => await session.PurgeRemoveAndChange(101, 1), Update);
        await Assert.That(await session.PurgeRemove(101)).IsEqualTo(1);
        await transaction.CommitAsync();

        await Assert.That(await NotesAsync(database)).IsEqualTo("1 north");
    }

    // A policy of one command is joined with 'OR' to that of every role, for that command alone: with the values of a
    // tenant, the role reaches no row of another one by any command that it was not given.
    [Test]
    public async Task With_values_a_policy_of_one_command_widens_no_other()
    {
        await using var database = await PurgeDatabase.CreateAsync();

        foreach (var command in Commands)
        {
            var sessions = database.Factory(await database.RoleAsync(["purge_" + command]));
            await using var session = await sessions.OpenSessionAsync(
                PurgeDatabase.ValuesOf(North)
            );

            var seen = await session.PurgeNotes().CountAsync();

            await Assert.That(seen).IsEqualTo(command == Select ? 2 : 1).Because(command);
            await Assert.That(await session.PurgeChange(101)).IsEqualTo(0).Because(command);
            await Assert.That(await session.PurgeRemove(101)).IsEqualTo(0).Because(command);

            // The insert is let through for 'insert', and its row is then not one that the role reads.
            await Assert
                .That(async () => await session.PurgeAdd(2, PurgeDatabase.South, "stolen"))
                .Throws<PostgresException>()
                .Because(command);
        }

        await Assert.That(await NotesAsync(database)).IsEqualTo("1 north,101 south");
    }

    // The application applies the values to its transaction (067), and the role adds what its policies give.
    [Test]
    public async Task Over_a_connection_with_values_a_role_has_its_tenant_and_what_its_policies_add()
    {
        await using var database = await PurgeDatabase.CreateAsync();
        await using var connection = new NpgsqlConnection(await database.RoleAsync(Janitor));
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var values = PurgeDatabase.ValuesOf(North);

        foreach (var setting in ((ISessionValues)values).Settings)
        {
            await using var apply = new NpgsqlCommand(
                "SELECT set_config($1, $2, true)",
                connection,
                transaction
            );

            apply.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Name });
            apply.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Value });
            await apply.ExecuteNonQueryAsync();
        }

        await using var session = GoodbPostgres.CreateSession(connection, transaction, values);

        await Assert.That(await session.PurgeChange(101)).IsEqualTo(0);
        await Assert.That(await session.PurgeRemoveAndChange(101, 1)).IsEqualTo(1);
        await transaction.CommitAsync();

        await Assert.That(await NotesAsync(database)).IsEqualTo("1 changed");
    }

    // One that says that it runs no command says nothing, and is held to all of them.
    [Test]
    [Arguments(PolicyCommands.None)]
    [Arguments((PolicyCommands)16)]
    public async Task A_statement_that_names_no_command_needs_all_four(PolicyCommands said)
    {
        await using var database = await PurgeDatabase.CreateAsync();
        var table = await NoteTableAsync(database);
        await using var dataSource = GoodbPostgres.CreateDataSource(await database.RoleAsync([]));
        await using var session = await dataSource.OpenAsync();

        var statement = new SqlStatement("SELECT 1")
        {
            PolicedTables = [table],
            PolicedCommands = [new TableCommands(table, said)],
        };

        await RefusedForAsync(
            async () => await session.ExecuteAsync(new AdmittedStatement(statement, [])),
            Select
        );
    }

    [Test]
    public async Task Each_policy_is_created_for_its_command_with_what_PostgreSQL_takes_there()
    {
        await using var database = await PurgeDatabase.CreateAsync();

        var policies = await database.RowsAsOwnerAsync(
            """
            SELECT polname, polcmd::text, polqual IS NOT NULL, polwithcheck IS NOT NULL
              FROM pg_policy WHERE polrelid = 'purge.note'::regclass ORDER BY polname COLLATE "C"
            """
        );

        await Assert
            .That(policies)
            .IsEquivalentTo([
                "janitor_delete d True False",
                "janitor_read r True False",
                "note_policy * True True",
                "note_purge_auditor_select_policy r True False",
                "note_purge_delete_delete_policy d True False",
                "note_purge_insert_insert_policy a False True",
                "note_purge_select_select_policy r True False",
                "note_purge_update_update_policy w True True",
            ]);
    }

    [Test]
    [Arguments(
        "janitor_delete",
        "DROP POLICY janitor_delete ON purge.note; "
            + "CREATE POLICY janitor_delete ON purge.note FOR UPDATE TO purge_janitor USING (true)"
    )]
    [Arguments(
        "janitor_delete",
        "DROP POLICY janitor_delete ON purge.note; "
            + "CREATE POLICY janitor_delete ON purge.note TO purge_janitor USING (true)"
    )]
    [Arguments(
        "note_policy",
        "DROP POLICY note_policy ON purge.note; "
            + "CREATE POLICY note_policy ON purge.note FOR SELECT USING (true)"
    )]
    public async Task A_policy_for_another_command_than_the_schema_says_is_refused(
        string policy,
        string change
    )
    {
        await using var database = await PurgeDatabase.CreateAsync();

        await database.ExecuteAsOwnerAsync(
            $"""
            DO $$
            DECLARE comment text := (SELECT obj_description(oid, 'pg_policy') FROM pg_policy
                                      WHERE polrelid = 'purge.note'::regclass AND polname = '{policy}');
            BEGIN
              {change};
              EXECUTE format('COMMENT ON POLICY {policy} ON purge.note IS %L', comment);
            END $$
            """
        );

        var login = await database.RoleAsync([]);
        await using var session = await database
            .Factory(login)
            .OpenSessionAsync(PurgeDatabase.ValuesOf(North));

        await Assert
            .That(async () => await session.PurgeNotes().ToListAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining(policy);
    }

    [Test]
    public async Task SQLite_is_as_before()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var without = await harness.Factory.OpenSessionAsync();

        await using var session = await harness.Factory.OpenSessionAsync(
            PurgeDatabase.ValuesOf(North)
        );

        await session.PurgeAddFolder(1, North, "north");
        await session.PurgeAdd(1, North, "new");

        await Assert.That(await session.PurgeNotes().CountAsync()).IsEqualTo(1);

        var refused = await Assert
            .That(async () => await without.PurgeRemove(1))
            .Throws<InvalidOperationException>();

        await Assert.That(refused!.Message).Contains(Refusal);

        // SQLite has no roles, so no policy of one command would let the statement through: none is named.
        await Assert.That(refused.Message).DoesNotContain("needs here");
    }

    private static async Task<string> NotesAsync(PurgeDatabase database) =>
        string.Join(
            ",",
            await database.RowsAsOwnerAsync("SELECT id, body FROM purge.note ORDER BY id")
        );

    private static string UserOf(string connection) =>
        new NpgsqlConnectionStringBuilder(connection).Username!;

    // As a binding would hold it, with the comments that Goodb wrote on the policies.
    private static async Task<PolicedTable> NoteTableAsync(PurgeDatabase database)
    {
        async Task<string> CommentAsync(string policy) =>
            (
                await database.RowsAsOwnerAsync(
                    "SELECT obj_description(oid, 'pg_policy') FROM pg_policy "
                        + $"WHERE polrelid = 'purge.note'::regclass AND polname = '{policy}'"
                )
            )[0];

        var ofRoles = new List<RolePolicy>();

        foreach (var (command, commands) in Single)
        {
            var name = $"note_purge_{command}_{command}_policy";

            ofRoles.Add(
                new RolePolicy(name, ["purge_" + command], await CommentAsync(name), false)
                {
                    Commands = commands,
                }
            );
        }

        // Those of the schema, which the database has and would otherwise not be declared.
        ofRoles.Add(await OfJanitorAsync("janitor_read", PolicyCommands.Select));
        ofRoles.Add(await OfJanitorAsync("janitor_delete", PolicyCommands.Delete));

        ofRoles.Add(
            new RolePolicy(
                "note_purge_auditor_select_policy",
                ["purge_auditor"],
                await CommentAsync("note_purge_auditor_select_policy"),
                ReadsValues: true
            )
            {
                Commands = PolicyCommands.Select,
            }
        );

        return new PolicedTable(
            "purge.note",
            "purge.Note",
            "note_policy",
            HoldsEverywhere: false,
            typeof(PurgeSessionValues),
            await CommentAsync("note_policy")
        )
        {
            RolePolicies = ofRoles,
        };

        async Task<RolePolicy> OfJanitorAsync(string name, PolicyCommands commands) =>
            new(name, ["purge_janitor"], await CommentAsync(name), ReadsValues: false)
            {
                Commands = commands,
            };
    }

    private static async Task RefusedForAsync(Func<Task> call, string command) =>
        await Assert
            .That(call)
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"'{command}'");

    // The rows are locked in a transaction, which the session has when a caller began one.
    private static async Task<bool> LockedAsync<T>(ISession session, IAsyncEnumerable<T> rows)
    {
        await using var work = await session.JoinOrBeginTransactionAsync();

        return await rows.AnyAsync();
    }

    // The statement of Goodb as PostgreSQL takes it from the role, without values, and rolled back. An error and no row
    // both say that the role could not.
    private static async Task<bool> ActsInPostgresAsync(
        string login,
        Func<ISession, Task<bool>> run
    )
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(login);

        var opened = await dataSource.OpenAsync();

        await using var session = ConfiguredSession.Over(
            _ => new UngatedSession(opened),
            GoodbPostgres.Dialect,
            new PostgreSqlOptions(),
            []
        );

        await using var transaction = await session.BeginTransactionAsync();

        try
        {
            return await run(session);
        }
        catch (PostgresException x) when (x.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return false;
        }
        catch (InvalidOperationException x) when (x.Message == "The command returned no row.")
        {
            return false;
        }
    }

    private static async Task<string> OutcomeAsync(
        ISessionFactory sessions,
        Func<ISession, Task<bool>> run
    )
    {
        await using var session = await sessions.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        try
        {
            return await run(session) ? "acted" : "nothing";
        }
        catch (InvalidOperationException x)
            when (x.Message.Contains(Refusal, StringComparison.Ordinal))
        {
            return "refused";
        }
    }
}
