using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.ColumnTypes;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>@postgres::column_type</c> (044): the column has another type, the C# member does not.</summary>
public sealed class ColumnTypeConformanceTests
{
    // Each of these starts a server of its own, which the rest of the suite leaves no room to start at once.
    private const string Explaining = "explaining-postgres";

    private static readonly Guid Ada = Guid.Parse("0a000000-0000-4000-8000-00000000000a");
    private static readonly Guid Grace = Guid.Parse("0b000000-0000-4000-8000-00000000000b");
    private static readonly Guid Legacy = Guid.Parse("0c000000-0000-4000-8000-00000000000c");
    private static readonly Guid External = Guid.Parse("0d000000-0000-4000-8000-00000000000d");
    private static readonly Guid Note = Guid.Parse("0e000000-0000-4000-8000-00000000000e");

    [Test]
    public async Task The_columns_have_the_types_that_the_schema_names()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var columns = await harness.RowsAsync(
            """
            SELECT a.attname, format_type(a.atttypid, a.atttypmod)
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            WHERE c.relname IN ('column_accounts', 'column_notes') AND a.attnum > 0 AND c.relkind = 'r'
                AND a.attname IN ('id', 'email', 'address', 'feeling', 'legacy', 'account_id')
            ORDER BY c.relname, a.attnum
            """
        );

        await Assert
            .That(string.Join(", ", columns))
            .IsEqualTo(
                "id character varying(36), email citext, address inet, feeling mood, "
                    + "legacy character(36), id character(36), account_id character varying(36)"
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_written_is_read_as_the_type_of_the_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await AddAdaAsync(session);
        var read = await session.AccountById(Ada).SingleAsync();
        var found = await session.GetAsync(new AccountKey(Ada));

        foreach (var account in new[] { inserted, read, found! })
        {
            await Assert.That(account.Id).IsEqualTo(Ada);
            await Assert.That(account.Email).IsEqualTo("Ada@example.org");
            await Assert.That(account.Feeling).IsEqualTo("calm");
            await Assert.That(account.Legacy).IsEqualTo(Legacy);
            await Assert.That(account.External).IsEqualTo(External);
            await Assert.That(account.Nickname).IsEqualTo("ada");
            await Assert.That(account.Code).IsEqualTo("ab");
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_map_is_found_and_read_by_columns_of_another_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);
        await session.AddCatalog(1);
        await session.AddCatalog(2);
        await session.AddPrice(Note, 1, External, Legacy, Ada);
        await session.AddMail(Grace, 1, "Shop@example.org");

        var row = await session.PriceOf(1, External, "Shop@example.org").SingleAsync();

        await Assert.That(row.Whole!.Id).IsEqualTo(Note);
        await Assert.That(row.Whole.Code).IsEqualTo(External);
        await Assert.That(row.Whole.Replacement).IsEqualTo(Legacy);
        await Assert.That(row.Whole.Maker?.Id).IsEqualTo(Ada);
        await Assert.That(row.Shaped!.Id).IsEqualTo(Note);
        await Assert.That(row.Shaped.Maker!.Id).IsEqualTo(Ada);
        await Assert.That(row.Replacement).IsEqualTo(Legacy);
        await Assert.That(row.Mail).IsEqualTo(Grace);

        var none = await session.PriceOf(2, External, "Shop@example.org").SingleAsync();

        await Assert.That(none.Whole).IsNull();
        await Assert.That(none.Shaped).IsNull();
        await Assert.That(none.Replacement).IsNull();
        await Assert.That(none.Mail).IsNull();

        var found = await session.CatalogsWithPrice(External, Legacy).ToListAsync();
        var items = await session.CatalogsWithItems(External).ToListAsync();

        await Assert.That(found.Select(x => x.Id)).IsEquivalentTo([1]);

        await Assert
            .That(items.Select(x => x.Price?.Code))
            .IsEquivalentTo(new Guid?[] { External, null });

        var held = (await session.ItemsInACollection(External).SingleAsync()).Catalogs;

        await Assert.That(held.Select(x => x.Id)).IsEquivalentTo([1, 2]);
        await Assert.That(held[0].Whole!.Id).IsEqualTo(Note);
        await Assert.That(held[0].Whole!.Maker?.Id).IsEqualTo(Ada);
        await Assert.That(held[0].Shaped!.Replacement).IsEqualTo(Legacy);
        await Assert.That(held[1].Whole).IsNull();
        await Assert.That(held[1].Shaped).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_null_branch_is_of_the_type_of_the_column_beside_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        var both = (await session.ChosenColumns(true, true, External, "Ada@example.org")).Single();
        var one = (await session.ChosenColumns(true, false, External, "Ada@example.org")).Single();

        await Assert.That((both.Id, both.Email, both.Feeling)).IsEqualTo((Ada, null, "calm"));
        await Assert.That((both.Legacy, both.External)).IsEqualTo((Legacy, External));
        await Assert.That((one.Legacy, one.External)).IsEqualTo((null, null));

        await Assert
            .That(await session.ChosenColumns(false, true, External, "Ada@example.org"))
            .IsEmpty();
    }

    // As 'citext' compares, and not as the text of the parameter.
    [Test]
    public async Task The_key_of_an_item_is_compared_as_its_column_compares()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCatalog(1);
        await session.AddMail(Grace, 1, "Shop@example.org");

        var row = await session.PriceOf(1, External, "SHOP@EXAMPLE.ORG").SingleAsync();

        await Assert.That(row.Mail).IsEqualTo(Grace);
    }

    [Test]
    public async Task The_parameter_is_compared_as_the_column_compares()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        var byEmail = await session.AccountByEmail("ADA@EXAMPLE.ORG").ToListAsync();
        var byAddress = await session.AccountsByAddress("10.0.0.1").ToListAsync();
        var byLegacy = await session.AccountsByLegacy(Legacy).ToListAsync();
        var byExternal = await session.AccountsByLegacy(External).ToListAsync();
        var byFeeling = await session.AccountsByFeelings(["calm", "angry"]).ToListAsync();
        var byLiteral = await session.AccountsOfLiterals().ToListAsync();
        var byId = await session.AccountsByIds([Ada, Grace]).ToListAsync();

        await Assert.That(byEmail.Count).IsEqualTo(1);
        await Assert.That(byAddress.Single().Address).IsEqualTo("10.0.0.1/32");
        await Assert.That(byLegacy.Count).IsEqualTo(1);
        await Assert.That(byExternal.Count).IsEqualTo(1);
        await Assert.That(byFeeling.Count).IsEqualTo(1);
        await Assert.That(byLiteral.Count).IsEqualTo(1);
        await Assert.That(byId.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Text_functions_read_the_column_as_text()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        var found = await session.AccountsByText("10.0").SingleAsync();
        var lowered = await session.AccountsLikeLowered("ADA@example.org").ToListAsync();

        await Assert.That(found.Email).IsEqualTo("Ada@example.org");
        await Assert.That(found.Shout).IsEqualTo("ADA@EXAMPLE.ORG");
        await Assert.That(found.Size).IsEqualTo("Ada@example.org".Length);
        await Assert.That(found.Both).IsEqualTo("Ada@example.org calm");
        await Assert.That(lowered.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task References_joins_and_collections_compare_keys_of_the_column_type(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);
        await session.AddNote(Note, Ada, "first");
        await session.AddMembership(Grace, Ada, "owner");
        await session.AddGrant(1, new MembershipKey(Grace, Ada), "Ada@example.org");

        var withNotes = await session.AccountsWithNotes().SingleAsync();
        var ofAccount = await session.NotesOfAccount("Ada@example.org").SingleAsync();
        var joined = await session.NotesJoined().SingleAsync();
        var first = await session.FirstNoteOf().SingleAsync();
        var grant = await session.Grants().SingleAsync();

        await Assert.That(withNotes.Notes.Single().Id).IsEqualTo(Note);
        await Assert.That(withNotes.Notes.Single().Account.Id).IsEqualTo(Ada);
        await Assert.That(ofAccount.Id).IsEqualTo(Note);
        await Assert.That(joined.Note).IsEqualTo(Note);
        await Assert.That(joined.Account).IsEqualTo(Ada);
        await Assert.That(first.Note).IsEqualTo("first");
        await Assert.That(first.Chosen).IsEqualTo(Legacy);
        await Assert.That(grant.Membership.Account.Id).IsEqualTo(Ada);
    }

    [Test]
    public async Task Columns_of_two_types_are_compared_and_copied()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);
        await session.AddNote(Note, Ada, "first");

        var copied = await session.CopyIntoNative(Ada);
        var native = await session.JoinedOnNative().ToListAsync();
        var text = await session.JoinedOnText().ToListAsync();

        await Assert.That(copied!.Native).IsEqualTo(Legacy);
        await Assert.That(copied.BackupEmail).IsEqualTo("calm");
        await Assert.That(native.Count).IsEqualTo(0);
        await Assert.That(text.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Updates_upserts_and_deletes_find_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        var rewritten = await session.Rewrite(Ada, "New@Example.org");
        var upserted = await session.UpsertAccount(Grace, "new@example.org", "angry");
        var feelings = await session.FeelingsOnce().ToListAsync();
        var forgotten = await session.Forget(Ada);

        await Assert.That(rewritten!.Email).IsEqualTo("new@example.org");
        await Assert.That(rewritten.BackupEmail).IsEqualTo("Ada@example.org");
        await Assert.That(rewritten.Address).IsNotNull();
        await Assert.That(upserted).IsEqualTo(Ada);
        await Assert.That(feelings.Single().Feeling).IsEqualTo("angry");
        await Assert.That(forgotten).IsEqualTo(Ada);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Aggregates_and_derived_queries_give_the_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        var extremes = await session.Extremes().SingleAsync();
        var wanted = await session.WithLoweredEmails("Ada@example.org").SingleAsync();
        var derived = await session.EmailsOfDerived("Ada@example.org").SingleAsync();

        await Assert.That(extremes.First).IsEqualTo("calm");
        await Assert.That(extremes.Last).IsEqualTo("calm");
        await Assert.That(extremes.Newest).IsEqualTo("Ada@example.org");
        await Assert.That(wanted.Wanted).IsEqualTo("Ada@example.org");
        await Assert.That(derived.Email).IsEqualTo("Ada@example.org");
    }

    [Test]
    public async Task A_function_of_the_database_is_given_the_type_of_the_member()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        var reversed = await session.ReversedAddresses().SingleAsync();

        await Assert.That(reversed.Address).IsEqualTo("23/1.0.0.01");
        await Assert.That(reversed.Feeling).IsEqualTo("mlac");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shared_part_of_a_key_is_compared_as_its_column(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPupil(Grace, Ada, "ada");
        await session.AddSeating(1, Grace, new PupilKey(Grace, Ada));

        var seated = await session.SeatingsOf(new PupilKey(Grace, Ada)).SingleAsync();

        await Assert.That(seated.Id).IsEqualTo(1);
        await Assert.That(seated.Pupil!.Name).IsEqualTo("ada");
    }

    [Test]
    [NotInParallel(Explaining)]
    public async Task A_key_in_a_text_column_is_found_through_its_index()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);
        await session.AddNote(Note, Ada, "first");

        await harness.ExecuteAsync(
            """
            INSERT INTO column_types.column_notes (id, account_id, label)
            SELECT gen_random_uuid()::text, (SELECT id FROM column_types.column_accounts LIMIT 1), 'x'
            FROM generate_series(1, 5000);
            INSERT INTO column_types.column_accounts (id, email, code)
            SELECT gen_random_uuid()::text, 'u' || i, 'ab' FROM generate_series(1, 5000) i;
            ANALYZE column_types.column_notes;
            ANALYZE column_types.column_accounts;
            """
        );

        await session.AccountById(Ada).SingleAsync();
        await session.GetAsync(new Schema.ColumnTypes.NoteKey(Note));

        var account = await PlanOfAsync(harness, @"= \$1::varchar\(36\)", "column_accounts");
        var note = await PlanOfAsync(harness, @"= \$1::char\(36\)", "column_notes");

        await Assert.That(account).Contains("Index Scan");
        await Assert.That(note).Contains("Index Scan");
    }

    [Test]
    [NotInParallel(Explaining)]
    public async Task Between_two_columns_the_one_outside_the_key_is_converted()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        await session.PupilsOfAccounts().ToListAsync();

        var plan = await PlanOfAsync(
            harness,
            @"""a""\.""external""::varchar\(36\) = ""p""\.""tenant""",
            "column_"
        );

        await Assert.That(plan).IsNotEqualTo("no plan logged");
    }

    [Test]
    [NotInParallel(Explaining)]
    public async Task A_column_of_a_reference_in_the_key_is_not_the_one_converted()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        await session.MembershipsOfExternals().ToListAsync();

        var plan = await PlanOfAsync(
            harness,
            @"""a""\.""external""::varchar\(36\) = ""m""\.""account_id""",
            "column_"
        );

        await Assert.That(plan).IsNotEqualTo("no plan logged");
    }

    [Test]
    [NotInParallel(Explaining)]
    public async Task A_part_of_a_composite_reference_in_the_key_is_not_the_one_converted()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        await session.BadgesOfExternals().ToListAsync();

        var plan = await PlanOfAsync(
            harness,
            @"""a""\.""external""::varchar\(36\) = ""b""\.""pupil_tenant""",
            "column_"
        );

        await Assert.That(plan).IsNotEqualTo("no plan logged");
    }

    [Test]
    [NotInParallel(Explaining)]
    public async Task A_shared_column_held_by_a_part_of_the_key_is_not_the_one_converted()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        await session.DesksOfExternals().ToListAsync();

        var plan = await PlanOfAsync(
            harness,
            @"""a""\.""external""::varchar\(36\) = ""d""\.""tenant""",
            "column_"
        );

        await Assert.That(plan).IsNotEqualTo("no plan logged");
    }

    [Test]
    [NotInParallel(Explaining)]
    public async Task A_key_of_one_column_is_not_converted_to_meet_a_part_of_a_key()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        await session.TokensOfMemberships().ToListAsync();

        var plan = await PlanOfAsync(
            harness,
            @"""t""\.""id"" = ""m""\.""account_id""::uuid",
            "column_"
        );

        await Assert.That(plan).IsNotEqualTo("no plan logged");
    }

    [Test]
    [NotInParallel(Explaining)]
    public async Task A_member_whose_column_a_reference_in_the_key_shares_is_not_the_one_converted()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        await session.LockersOfExternals().ToListAsync();

        var plan = await PlanOfAsync(
            harness,
            @"""a""\.""external""::varchar\(36\) = ""l""\.""tenant""",
            "column_"
        );

        await Assert.That(plan).IsNotEqualTo("no plan logged");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_composite_key_is_written_as_its_columns(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBallot("calm", 1);

        await session.AddVote(7, new BallotKey("calm", 1));

        var vote = await session.VotesOf(new BallotKey("calm", 1)).SingleAsync();
        await Assert.That(vote.Id).IsEqualTo(7);
    }

    // The statement compares the part of the key with the column of the row, which have to meet as one type.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shared_part_is_compared_with_the_column_of_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPupil(Grace, Ada, "ada");
        await session.AddPupil(Legacy, Ada, "other");
        // The row is new, so that it is inserted with its tenant alone.
        await session.Reseat(1, Grace, new PupilKey(Grace, Ada));

        await session.SeatPupil(1, new PupilKey(Grace, Ada));
        await session.Reseat(1, Grace, new PupilKey(Grace, Ada));

        await Assert
            .That(async () => await session.SeatPupil(1, new PupilKey(Legacy, Ada)))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That(async () => await session.Reseat(1, Grace, new PupilKey(Legacy, Ada)))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That((await session.SeatingsOf(new PupilKey(Grace, Ada)).SingleAsync()).Id)
            .IsEqualTo(1);
    }

    // 046: the nodes of a shape that 'into' builds read the same columns as the generated records.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_column_type_is_read_into_a_type_of_the_user_at_every_depth(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);
        await session.AddNote(Note, Ada, "first");

        var sheet = await session.AccountsTyped().SingleAsync();
        var note = sheet.Notes.Single();

        await Assert.That(sheet.Id).IsEqualTo(Ada);
        await Assert.That(sheet.Email).IsEqualTo("Ada@example.org");
        await Assert.That(sheet.External).IsEqualTo(External);
        await Assert.That(note.Id).IsEqualTo(Note);
        await Assert.That(note.Account).IsEqualTo(new AccountCard(Ada, "Ada@example.org"));
    }

    // A CASE with a branch NULL has the type of the other branch, which the column of another type takes (052).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_null_branch_is_written_to_a_column_of_another_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAdaAsync(session);

        var kept = await session.PickAccount(
            Ada,
            true,
            "10.0.0.2",
            "calm",
            Legacy,
            External,
            "kim",
            Note
        );
        var taken = await session.PickAccount(
            Ada,
            false,
            "10.0.0.2",
            "calm",
            Legacy,
            External,
            "kim",
            Note
        );

        await Assert.That(kept!.Address).StartsWith("10.0.0.2");
        await Assert.That(kept.Feeling).IsEqualTo("calm");
        await Assert
            .That((kept.Legacy, kept.External, kept.Native))
            .IsEqualTo(((Guid?)Legacy, (Guid?)null, (Guid?)Note));
        await Assert.That(kept.Nickname).IsEqualTo("kim");
        await Assert.That(taken!.Address).IsNull();
        await Assert.That(taken.Feeling).IsNull();
        await Assert
            .That((taken.Legacy, taken.External, taken.Native))
            .IsEqualTo(((Guid?)null, (Guid?)External, (Guid?)null));
        await Assert.That(taken.Nickname).IsNull();
    }

    private static Task<Account> AddAdaAsync(ISession session) =>
        session
            .AddAccount(Ada, "Ada@example.org", "10.0.0.1", "calm", Legacy, External, "ada")
            .AsTask();

    // The plan of the statement that the server logged, which it may do a moment after it returns the rows.
    private static async Task<string> PlanOfAsync(
        ProviderHarness harness,
        string statement,
        string table
    )
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var log = await harness.ServerLogAsync();
            // A statement and its plan take several lines, up to the next statement.
            var plan = Regex.Match(
                log,
                $@"Query Text:(?:(?!Query Text).)*?{statement}(?:(?!Query Text).)*?\n\s*(?<node>[^\n]*Scan[^\n]* on {table}[^\n]*)",
                RegexOptions.Singleline
            );

            if (plan.Success)
            {
                return plan.Groups["node"].Value;
            }

            await Task.Delay(100);
        }

        return "no plan logged";
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_of_a_list_are_written_to_columns_of_another_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.AddAccounts([
            new NewAccount(Ada, "Ada@example.org", "10.0.0.1", "calm", Legacy, "ada"),
            new NewAccount(Grace, "grace@example.org", null, null, null, null),
        ]);

        var ada = await session.AccountById(Ada).SingleAsync();
        var grace = await session.AccountById(Grace).SingleAsync();

        await Assert.That(written).IsEqualTo(2);
        await Assert.That(ada.Email).IsEqualTo("Ada@example.org");
        await Assert.That(ada.Feeling).IsEqualTo("calm");
        await Assert.That(ada.Legacy).IsEqualTo(Legacy);
        await Assert.That(ada.Nickname).IsEqualTo("ada");
        await Assert.That(grace.Address).IsNull();
        await Assert.That(grace.Feeling).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_update_of_a_list_reads_columns_of_another_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.PutAccounts([new NewAccount(Ada, "ada@example.org", null, null, null, null)]);

        await session.PutAccounts([
            new NewAccount(Grace, "ada@example.org", "10.0.0.1", "calm", Legacy, null),
        ]);

        var ada = await session.AccountById(Ada).SingleAsync();

        await Assert.That(ada.BackupEmail).IsEqualTo("ada@example.org");
        await Assert.That(ada.Feeling).IsEqualTo("calm");
        await Assert.That(ada.Legacy).IsEqualTo(Legacy);
        await Assert.That(ada.Native).IsEqualTo(Legacy);
        await Assert.That(ada.Address).IsNotNull();
    }

    // The array of a parameter has a type before any of its values has one.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_column_of_another_type_is_null_in_the_first_row_of_a_list(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddAccounts([
            new NewAccount(Grace, "grace@example.org", null, null, null, null),
            new NewAccount(Ada, "Ada@example.org", "10.0.0.1", "calm", Legacy, "ada"),
        ]);

        var ada = await session.AccountById(Ada).SingleAsync();
        var grace = await session.AccountById(Grace).SingleAsync();

        await Assert.That(grace.Address).IsNull();
        await Assert.That(grace.Feeling).IsNull();
        await Assert.That(grace.Legacy).IsNull();
        await Assert.That(ada.Feeling).IsEqualTo("calm");
        await Assert.That(ada.Legacy).IsEqualTo(Legacy);
    }
}
