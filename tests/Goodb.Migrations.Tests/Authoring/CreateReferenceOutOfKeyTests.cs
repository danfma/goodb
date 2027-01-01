using Goodb.SourceGeneration.Emit;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// #287: what <c>create</c> writes where a reference goes while a key changes: that of its own entity, or that of its target.
/// </summary>
public class CreateReferenceOutOfKeyTests
{
    private const string OneKey = "entity Room { id: Int @primary; b: Int } ";
    private const string TwoKeys = "entity Room { id: Int; b: Int; rules { primary(b, id) } } ";

    private const string InKey =
        "entity Slot { room: Room; id: Int; day: Int; rules { primary(room, day) } } ";

    private const string OutOfKey =
        "entity Slot { id: Int; day: Int; rules { primary(id, day) } } ";

    private const string Plain = "entity Slot { id: Int @primary } ";
    private const string Referring = "entity Slot { id: Int @primary; room: Room } ";

    private const string Widening = "external entity Room { id: Long @primary; b: Int } ";

    private const string Visited =
        "entity Slot { visit: Visit?; id: Int; day: Int; rules { primary(id, day) } } ";

    private const string Visit = "entity Visit { id: Int @primary; room: Room } ";

    private const string Seats = "entity Seat { room: Room; n: Int; rules { primary(room, n) } } ";

    private const string Desks = "entity Desk { seat: Seat; d: Int; rules { primary(seat, d) } } ";

    private const string Mid = "entity Mid { id: Int @primary } ";

    private const string RoomOfMid =
        "external entity Room { mid: Mid; b: Int; rules { primary(mid, b) } } ";

    private const string LastVisited =
        "external entity Room { id: Int @primary; b: Int; last: Slot? } ";

    // The last one has a key that another reference is in, and two that are not.
    [Test]
    [Arguments(OneKey + InKey, OneKey + OutOfKey)]
    [Arguments(OneKey + InKey, OneKey + "entity Slot { id: Int @primary; day: Int }")]
    [Arguments(OneKey + InKey, OutOfKey)]
    [Arguments(OneKey + InKey, TwoKeys + OutOfKey)]
    [Arguments(OneKey + InKey, TwoKeys + InKey)]
    [Arguments(TwoKeys + InKey, TwoKeys + OutOfKey)]
    [Arguments("external " + OneKey + InKey, "external " + OneKey + OutOfKey)]
    [Arguments(
        TwoKeys
            + "entity Slot { b: Int; room: Room by (b shared, id); id: Int; rules { primary(b, room.id) } }",
        TwoKeys + "entity Slot { b: Int; id: Int; rules { primary(b, id) } }"
    )]
    [Arguments(
        OneKey
            + "entity Slot { room: Room; id: Int; day: Int; up: Slot?; rules { primary(room, day) } }",
        OneKey + OutOfKey
    )]
    [Arguments(
        OneKey
            + InKey
            + "entity Seat { slot: Slot; id: Int; n: Int; rules { primary(slot, n) } } entity Note { id: Int @primary; slot: Slot; other: Slot }",
        TwoKeys
            + OutOfKey
            + "entity Seat { id: Int; n: Int; rules { primary(id, n) } } entity Note { id: Int @primary; other: Slot }"
    )]
    [Arguments(
        OneKey + InKey + "entity Seat { slot: Slot; n: Int; rules { primary(slot, n) } }",
        TwoKeys + OutOfKey + "entity Seat { slot: Slot; n: Int; rules { primary(slot, n) } }"
    )]
    [Arguments(OneKey + InKey + "entity Note { id: Int @primary; slot: Slot }", TwoKeys + OutOfKey)]
    public async Task A_reference_leaves_the_key_in_one_file(string before, string after)
    {
        var first = Schemas.Created([], Module(before));

        var second = Schemas.Created([first], Module(after));

        await Assert.That(second).DoesNotContain("waits for");
        await Assert.That(Schemas.Created([first, Completed(second)], Module(after))).IsEmpty();
    }

    [Test]
    public async Task The_key_goes_before_the_reference_and_both_before_the_key_of_the_target()
    {
        var first = Schemas.Created([], Module(OneKey + InKey));

        var second = Schemas.Created([first], Module(TwoKeys + OutOfKey));

        await Assert.That(PlaceOf("remove primary(room, day)")).IsLessThan(PlaceOf("keep room"));
        await Assert.That(PlaceOf("keep room")).IsLessThan(PlaceOf("add primary(b, id)"));
        await Assert
            .That(PlaceOf("add primary(b, id)"))
            .IsLessThan(PlaceOf("add primary(id, day)"));

        int PlaceOf(string change)
        {
            var place = second.IndexOf(change, StringComparison.Ordinal);

            return place >= 0 ? place : throw new InvalidOperationException(second);
        }
    }

    // The key of an external entity is declared before every 'declare', so it waits for what cannot go before that.
    [Test]
    [Arguments(OneKey + InKey, TwoKeys + OutOfKey, "`Slot.room`")]
    [Arguments(
        OneKey + InKey + "entity Note { id: Int @primary; room: Room }",
        TwoKeys + OutOfKey + "entity Note { id: Int @primary; room: Room }",
        "`Slot.room`"
    )]
    [Arguments(
        OneKey + Referring + "external entity Visit { id: Int @primary; slot: Slot }",
        TwoKeys + "external entity Visit { id: Int @primary }",
        "`Slot`"
    )]
    [Arguments(
        OneKey
            + Referring
            + "entity Hall { id: Int @primary } entity Note { id: Int @primary; of: Slot }",
        TwoKeys + "entity Hall { id: Int @primary } entity Note { id: Int @primary; of: Hall }",
        "`Slot`"
    )]
    public async Task An_external_key_waits_for_what_reads_the_one_before(
        string before,
        string after,
        string waitedFor
    )
    {
        var schema = Module("external " + after);
        var first = Schemas.Created([], Module("external " + before));

        var second = Schemas.Created([first], schema);
        var third = Schemas.Created([first, Completed(second)], schema);

        await Assert.That(second).Contains($"The key of `Room` waits for {waitedFor}");
        await Assert.That(second).DoesNotContain("external entity Room");

        await Assert.That(third).Contains("external entity Room").And.DoesNotContain("waits for");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], schema))
            .IsEmpty();
    }

    [Test]
    public async Task An_external_key_waits_for_a_kept_entity_that_comes_back_without_its_reference()
    {
        var schema = Module("external " + TwoKeys + Plain);
        var first = Schemas.Created([], Module("external " + OneKey + Referring));
        var kept = Schemas.Created([first], Module("external " + OneKey));

        var third = Schemas.Created([first, kept], schema);
        var fourth = Schemas.Created([first, kept, Completed(third)], schema);

        await Assert.That(third).Contains("restore entity Slot").And.Contains("waits for");
        await Assert.That(fourth).Contains("external entity Room");
        await Assert
            .That(Schemas.Created([first, kept, Completed(third), fourth], schema))
            .IsEmpty();
    }

    [Test]
    [Arguments(OneKey, TwoKeys)]
    [Arguments(OneKey, "entity Room { id: Uuid @primary; b: Int } ")]
    [Arguments(TwoKeys, "entity Room { id: Uuid; b: Int; rules { primary(b, id) } } ")]
    [Arguments(TwoKeys, "entity Room { id: Int; c: Int; rules { primary(c, id) } } ")]
    public async Task A_reference_that_was_kept_over_another_key_goes_first(
        string room,
        string later
    )
    {
        var schema = Module("external " + later + Plain);
        var first = Schemas.Created([], Module("external " + room + Referring));
        var kept = Schemas.Created([first], Module("external " + later));

        var third = Schemas.Created([first, kept], schema);

        await Assert
            .That(third)
            .Contains("to go first")
            .And.Contains("// alter entity Slot { drop room }")
            .And.DoesNotContain("restore");

        var dropped = "module m\n\nalter entity Slot { drop room }\n";
        var fourth = Schemas.Created([first, kept, dropped], schema);

        await Assert.That(fourth).Contains("restore entity Slot");
        await Assert.That(Schemas.Created([first, kept, dropped, fourth], schema)).IsEmpty();
    }

    // #345: 'restore' takes a key that only becomes wider, so nothing waits.
    [Test]
    [Arguments("id: Int @primary", "id: Long @primary")]
    [Arguments(
        "id: Int; b: Int; rules { primary(b, id) }",
        "id: Long; b: Int; rules { primary(b, id) }"
    )]
    public async Task An_external_key_that_becomes_wider_is_written_with_the_entity_that_comes_back(
        string key,
        string wider
    )
    {
        var schema = Module($"external entity Room {{ {wider} }} " + Plain);
        var room = $"external entity Room {{ {key} }} ";
        var first = Schemas.Created([], Module(room + Referring));
        var kept = Schemas.Created([first], Module(room));

        var third = Schemas.Created([first, kept], schema);

        await Assert
            .That(third)
            .Contains("external entity Room")
            .And.Contains("restore entity Slot")
            .And.Contains("keep room")
            .And.DoesNotContain("todo");

        await Assert.That(Schemas.Created([first, kept, third], schema)).IsEmpty();
    }

    [Test]
    [Arguments(
        InKey,
        "entity Slot { main: Room?; id: Int; day: Int; rules { primary(id, day) } }",
        "keep room",
        "`Slot.main`"
    )]
    [Arguments(
        InKey,
        "entity Slot { main: Room?; id: Int; day: Int; rules { primary(id, day); index(main, day); unique(main.b, id) } }",
        "keep room",
        "`Slot.main`"
    )]
    [Arguments(
        "entity Hotel { id: Int @primary } entity Stay { id: Int @primary; room: Room } entity Bill { id: Int @primary; of: Stay }",
        "entity Hotel { id: Int @primary } entity Bill { id: Int @primary; of: Hotel; room: Room? }",
        "keep entity Stay",
        "`Bill.room`"
    )]
    [Arguments(
        InKey,
        OutOfKey
            + "entity Visit { id: Int @primary; room: Room } entity Fee { id: Int @primary; of: Visit }",
        "keep room",
        "`Visit`"
    )]
    public async Task What_leaves_is_written_and_only_the_new_reference_waits(
        string before,
        string after,
        string written,
        string waiting
    )
    {
        var schema = Module("external " + TwoKeys + after);
        var first = Schemas.Created([], Module("external " + OneKey + before));

        var second = Schemas.Created([first], schema);
        var third = Schemas.Created([first, Completed(second)], schema);

        await Assert.That(second).Contains(written).And.Contains("The key of `Room` waits for");
        await Assert.That(second).Contains(waiting + " is new, and comes with the key.");
        await Assert.That(third).Contains("external entity Room").And.DoesNotContain("waits for");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], schema))
            .IsEmpty();
    }

    // One that the key of its entity needs is added over the key that there is, and follows it with the others.
    [Test]
    public async Task A_new_reference_in_the_key_does_not_wait()
    {
        const string after =
            "entity Slot { main: Room; id: Int; day: Int; rules { primary(main, day) } }";

        var schema = Module("external " + TwoKeys + after);
        var first = Schemas.Created([], Module("external " + OneKey + InKey));

        var second = Schemas.Created([first], schema);
        var third = Schemas.Created([first, Completed(second)], schema);

        await Assert.That(second).Contains("keep room").And.Contains("add primary(main, day)");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], schema))
            .IsEmpty();
    }

    [Test]
    [Arguments("room: Room", "")]
    [Arguments("room: Room", "rules { index(room.b) }")]
    public async Task A_reference_that_stays_is_declared_with_the_key_and_not_before(
        string reference,
        string rules
    )
    {
        const string note = "entity Note { id: Int @primary; ";
        var schema = Module("external " + TwoKeys + OutOfKey + note + $"room: Room; {rules} }}");

        var first = Schemas.Created(
            [],
            Module("external " + OneKey + InKey + note + reference + " }")
        );

        var second = Schemas.Created([first], schema);
        var third = Schemas.Created([first, Completed(second)], schema);

        await Assert.That(second).Contains("keep room").And.DoesNotContain("entity Note");
        await Assert.That(third).Contains("alter room: Room");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], schema))
            .IsEmpty();
    }

    [Test]
    public async Task One_in_the_key_that_was_kept_over_another_goes_by_a_declare()
    {
        var schema = Module("external " + TwoKeys + Plain);

        var first = Schemas.Created(
            [],
            Module(
                "external "
                    + OneKey
                    + "entity Slot { id: Int; room: Room; rules { primary(room, id) } }"
            )
        );

        var kept = Schemas.Created([first], Module("external " + TwoKeys));

        var third = Schemas.Created([first, kept], schema);

        const string advice = "declare { alter entity Slot { drop room } } run { todo }";
        await Assert.That(third).Contains("// " + advice);

        var dropped = "module m\n\n" + advice.Replace(" todo ", " ") + "\n";
        var fourth = Schemas.Created([first, kept, dropped], schema);

        await Assert.That(fourth).Contains("restore entity Slot");

        await Assert
            .That(Schemas.Created([first, kept, dropped, Completed(fourth)], schema))
            .IsEmpty();
    }

    // A key that holds the values of the one before takes the kept column back.
    [Test]
    [Arguments(OneKey, "entity Room { id: Int @primary; b: Int; c: Int? } ")]
    [Arguments(OneKey, "entity Room { id: Long @primary; b: Int } ")]
    [Arguments(TwoKeys, "entity Room { id: Long; b: Int; rules { primary(b, id) } } ")]
    public async Task A_reference_that_was_kept_over_a_key_that_holds_it_stays_kept(
        string room,
        string later
    )
    {
        var schema = Module(later + Plain);
        var first = Schemas.Created([], Module(room + Referring));
        var kept = Schemas.Created([first], Module(room));
        var changed = Completed(Schemas.Created([first, kept], Module(later)));

        var fourth = Schemas.Created([first, kept, changed], schema);

        await Assert.That(fourth).Contains("restore entity Slot").And.Contains("keep room");
        await Assert.That(Schemas.Created([first, kept, changed, fourth], schema)).IsEmpty();
    }

    // #345: a key that went and came back while the entity was kept is the one of its columns.
    [Test]
    [Arguments("external " + TwoKeys)]
    [Arguments(Widening)]
    public async Task A_key_that_came_back_while_an_entity_was_kept_asks_for_nothing(string other)
    {
        const string room = "external " + OneKey;
        var history = new List<string> { Schemas.Created([], Module(room + Referring)) };

        foreach (var schema in (string[])[room, other])
        {
            history.Add(Schemas.Created(history, Module(schema)));
        }

        var last = Schemas.Created(history, Module(room + Plain));

        await Assert
            .That(last)
            .Contains("external entity Room")
            .And.Contains("restore entity Slot")
            .And.Contains("keep room")
            .And.DoesNotContain("todo");

        await Assert.That(Schemas.Created([.. history, last], Module(room + Plain))).IsEmpty();
    }

    // #345: what is new comes with the key, and with what it refers to; what the external entity loses does not.
    [Test]
    [Arguments(LastVisited + Referring, "external " + TwoKeys)]
    [Arguments("external " + OneKey + InKey, "external " + TwoKeys + Visited + Visit)]
    [Arguments(
        LastVisited + InKey,
        "external entity Room { id: Int; b: Int; last: Slot?; rules { primary(b, id) } } "
            + OutOfKey
    )]
    [Arguments(
        "external " + OneKey + InKey,
        "external "
            + TwoKeys
            + OutOfKey
            + "entity Visit { id: Int @primary; room: Room; rules { index(room.b) } }"
    )]
    public async Task A_second_create_has_the_key_that_waited(string before, string after)
    {
        var first = Schemas.Created([], Module(before));

        var second = Schemas.Created([first], Module(after));
        var third = Schemas.Created([first, Completed(second)], Module(after));

        await Assert.That(second).Contains("The key of `Room` waits for");
        await Assert.That(third).Contains("primary(b, id)").And.DoesNotContain("waits for");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], Module(after)))
            .IsEmpty();
    }

    // #345: 'create' writes no such change, with or without what leaves, and says that and nothing of its own doing.
    [Test]
    [Arguments("", "")]
    [Arguments(InKey, OutOfKey)]
    public async Task What_no_order_helps_is_refused_for_its_own_reason(string before, string after)
    {
        const string note = "entity Note { id: Int @primary; b: Int; room: Room";

        var first = Schemas.Created([], Module("external " + OneKey + before + note + " }"));
        var schema = Module("external " + TwoKeys + after + note + " by (b shared, id) }");

        var refused = Assert.Throws<InvalidOperationException>(() =>
            Schemas.Created([first], schema)
        );

        await Assert
            .That(refused.Message)
            .EndsWith(
                "Note.room would be held by other columns than it is; write it with 'declare'."
            );
    }

    // The reference cannot wait, nor the entity that it goes to. 'Stay.room' would be kept with columns that nothing made.
    [Test]
    public async Task What_would_be_kept_with_other_columns_is_refused()
    {
        var first = Schemas.Created(
            [],
            Module(
                "external "
                    + OneKey
                    + "entity Stay { id: Int @primary; room: Room } entity Bill { id: Int @primary; of: Stay? }"
            )
        );

        var schema = Module(
            "external " + TwoKeys + Visit + "entity Bill { id: Int @primary; of: Visit? }"
        );

        var refused = Assert.Throws<InvalidOperationException>(() =>
            Schemas.Created([first], schema)
        );

        await Assert
            .That(refused.Message)
            .Contains("'Stay.room' leaves while the key of 'Room' changes");

        // As the message says.
        var leaving = Schemas.Created(
            [first],
            Module("external " + OneKey + "entity Bill { id: Int @primary }")
        );

        var second = Schemas.Created([first, leaving], schema);

        await Assert.That(second).Contains("create entity Visit");
        await Assert.That(Schemas.Created([first, leaving, Completed(second)], schema)).IsEmpty();
    }

    // #389: nothing alters the columns that hold the key of an external entity, be it adopted in this migration, or held
    // by the key of what the reference goes to.
    [Test]
    [Arguments("external " + OneKey, "", "Room", "entity Room { id: Long @primary; b: Int } ", "")]
    [Arguments("external " + OneKey, Seats, "Seat", Widening, Seats)]
    [Arguments("external " + OneKey, "", "Room", Widening, "")]
    [Arguments(
        "external entity Room { id: String(8) @primary } ",
        "",
        "Room",
        "external entity Room { id: String(16) @primary } ",
        ""
    )]
    [Arguments(
        "external entity Room { id: Decimal(8, 2) @primary } ",
        "",
        "Room",
        "entity Room { id: Decimal(10, 2) @primary } ",
        ""
    )]
    [Arguments(
        "external " + OneKey,
        Seats,
        "Seat",
        "entity Room { id: Long @primary; b: Int } ",
        Seats
    )]
    [Arguments("external " + OneKey, Seats + Desks, "Desk", Widening, Seats + Desks)]
    [Arguments(
        "external " + OneKey,
        Seats,
        "Seat",
        Widening,
        "entity Seat { room: Room; n: Long; rules { primary(room, n) } } "
    )]
    public async Task A_wider_external_key_waits_for_what_leaves_with_columns_that_nothing_widens(
        string room,
        string others,
        string target,
        string wider,
        string later
    )
    {
        var first = Schemas.Created([], Module(room + others + Billed("Stay") + Stay(target)));
        var schema = Module(wider + later + Billed("Hotel"));

        var second = Schemas.Created([first], schema);
        var third = Schemas.Created([first, Completed(second)], schema);

        await Assert
            .That(second)
            .Contains("The key of `Room` waits for `Stay`")
            .And.Contains("keep entity Stay")
            .And.DoesNotContain("entity Room");

        await Assert.That(third).Contains("entity Room").And.DoesNotContain("waits for");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], schema))
            .IsEmpty();
    }

    // #389: 'alter' takes the columns that refer to a key of the project along, also where an external entity stands between.
    [Test]
    [Arguments(
        "external " + OneKey + Seats,
        "Seat",
        "external " + OneKey + "entity Seat { room: Room; n: Long; rules { primary(room, n) } } "
    )]
    [Arguments(
        Mid + RoomOfMid + Seats,
        "Seat",
        "entity Mid { id: Long @primary } " + RoomOfMid + Seats
    )]
    public async Task A_key_of_the_project_that_becomes_wider_waits_for_nothing(
        string before,
        string target,
        string after
    )
    {
        var first = Schemas.Created([], Module(before + Billed("Stay") + Stay(target)));
        var schema = Module(after + Billed("Hotel"));

        var second = Schemas.Created([first], schema);

        await Assert
            .That(second)
            .Contains(": Long")
            .And.Contains("keep entity Stay")
            .And.DoesNotContain("waits for");

        await Assert.That(Schemas.Created([first, Completed(second)], schema)).IsEmpty();
    }

    // #389: both are an INTEGER there, so that the column has the type that is recorded.
    [Test]
    [Arguments("", "Room", "entity Room { id: Long @primary; b: Int } ")]
    [Arguments(Seats, "Seat", Widening + Seats)]
    public async Task A_key_that_becomes_wider_waits_for_nothing_on_sqlite_alone(
        string others,
        string target,
        string after
    )
    {
        var first = Schemas.CreatedFor(
            TargetDatabase.Sqlite,
            [],
            Module("external " + OneKey + others + Billed("Stay") + Stay(target))
        );

        var second = Schemas.CreatedFor(
            TargetDatabase.Sqlite,
            [first],
            Module(after + Billed("Hotel"))
        );

        await Assert
            .That(second)
            .Contains("entity Room")
            .And.Contains("keep entity Stay")
            .And.DoesNotContain("waits for");
    }

    // #389: the new entity cannot wait, as a reference that stays goes to it now.
    [Test]
    [Arguments("", "Room", "entity Room { id: Long @primary; b: Int } ")]
    [Arguments(Seats, "Seat", Widening + Seats)]
    public async Task What_would_be_kept_with_a_wider_type_is_refused(
        string others,
        string target,
        string after
    )
    {
        var first = Schemas.Created(
            [],
            Module("external " + OneKey + others + Billed("Stay") + Stay(target))
        );

        var schema = Module(after + Visit + Billed("Visit"));

        var refused = Assert.Throws<InvalidOperationException>(() =>
            Schemas.Created([first], schema)
        );

        await Assert
            .That(refused.Message)
            .Contains($"'Stay.to' leaves while the key of '{target}' changes");
    }

    // #299: the column of a reference that stays is of the project, and nothing widens it but the SQL of a person.
    [Test]
    [Arguments("external " + OneKey, "", "Room", Widening, "", "", "\"to_id\" bigint")]
    [Arguments(
        "external " + OneKey,
        "",
        "Room",
        "entity Room { id: Long @primary; b: Int } ",
        "",
        "",
        "\"to_id\" bigint"
    )]
    [Arguments(OneKey, "", "Room", Widening, "", "", "\"to_id\" bigint")]
    [Arguments(
        "external " + OneKey,
        Seats,
        "Seat",
        Widening,
        Seats,
        "alter entity Seat {",
        "\"to_room_id\" bigint"
    )]
    [Arguments(
        "external " + OneKey,
        Seats,
        "Seat",
        Widening,
        "entity Seat { room: Room; n: Long; rules { primary(room, n) } } ",
        "alter entity Seat {",
        "\"to_room_id\" bigint"
    )]
    [Arguments(
        "external entity Room { id: String(8) @primary } ",
        "",
        "Room",
        "external entity Room { id: String(16) @primary } ",
        "",
        "",
        "\"to_id\" varchar(16)"
    )]
    public async Task The_column_of_a_reference_that_stays_is_left_to_a_person(
        string room,
        string others,
        string target,
        string wider,
        string later,
        string alsoDeclared,
        string column
    )
    {
        var first = Schemas.Created([], Module(room + others + Stay(target)));
        var schema = Module(wider + later + Stay(target));

        var second = Schemas.Created([first], schema);

        await Assert
            .That(second)
            .Contains("declare {")
            .And.Contains(alsoDeclared)
            .And.Contains($"alter to: {target}")
            .And.Contains($"postgres: \"m\".\"stay\".{column}")
            .And.Contains("  todo");

        await Assert.That(Schemas.Created([first, Completed(second)], schema)).IsEmpty();
    }

    // #299: the type is that of the key under the new name too, which the column or its table takes in the same file.
    [Test]
    [Arguments(
        "entity Stay { id: Int @primary; to: Room @column(\"place\") } ",
        "\"stay\".\"place\" bigint (was \"to_id\")"
    )]
    [Arguments(
        "@table(\"stays\") entity Stay { id: Int @primary; to: Room } ",
        "\"stays\".\"to_id\" bigint"
    )]
    public async Task A_column_that_takes_another_name_is_left_to_a_person_too(
        string later,
        string column
    )
    {
        var first = Schemas.Created([], Module("external " + OneKey + Stay("Room")));
        var schema = Module(Widening + later);

        var second = Schemas.Created([first], schema);

        await Assert
            .That(second)
            .Contains("alter to: Room")
            .And.Contains($"postgres: \"m\".{column}")
            .And.Contains("  todo");

        await Assert.That(Schemas.Created([first, Completed(second)], schema)).IsEmpty();
    }

    // #299: who keeps what the policy held leaves its column as it is, so the SQL of the 'declare' does not ask for it.
    [Test]
    public async Task What_a_person_may_keep_is_told_apart_from_what_the_declare_widens()
    {
        const string session = "session at: Int; ";
        const string held = "// postgres: \"m\".\"ticket\".\"room_id\" bigint";

        var first = Schemas.Created(
            [],
            Module(
                session
                    + "external "
                    + OneKey
                    + Stay("Room")
                    + "entity Ticket { id: Int @primary; room: Room; rules { postgres::policy(room == session.at) } }"
            )
        );

        var second = Schemas.Created(
            [first],
            Module(session + Widening + Stay("Room") + "entity Ticket { id: Int @primary }")
        );

        var said = second.IndexOf("no statement gives it", StringComparison.Ordinal);

        await Assert.That(said).IsGreaterThan(second.IndexOf("  todo", StringComparison.Ordinal));
        await Assert.That(second[said..]).Contains(held).And.DoesNotContain("\"stay\"");
        await Assert.That(second[..said]).Contains("\"stay\".\"to_id\" bigint");
        await Assert.That(second[..said]).DoesNotContain("\"ticket\"");
    }

    // #299: a new entity refers to the key that the SQL of the 'declare' gives 'Seat', so it comes after that.
    [Test]
    public async Task A_new_entity_waits_for_the_key_that_does_not_follow()
    {
        var first = Schemas.Created([], Module("external " + OneKey + Seats));

        var second = Schemas.Created([first], Module(Widening + Seats + Stay("Seat")));

        await Assert.That(second).Contains("  todo");

        await Assert
            .That(second.IndexOf("create entity Stay", StringComparison.Ordinal))
            .IsGreaterThan(second.IndexOf("  todo", StringComparison.Ordinal));
    }

    // #299: 'alter' widens the columns that follow the key of the project, and SQLite has one type for both.
    [Test]
    public async Task A_reference_that_stays_follows_a_key_of_the_project_through_an_external_one()
    {
        var first = Schemas.Created([], Module(Mid + RoomOfMid + Stay("Room")));
        var schema = Module("entity Mid { id: Long @primary } " + RoomOfMid + Stay("Room"));

        var second = Schemas.Created([first], schema);

        await Assert.That(second).Contains(": Long").And.DoesNotContain("todo");
        await Assert.That(Schemas.Created([first, second], schema)).IsEmpty();
    }

    [Test]
    public async Task A_reference_that_stays_asks_for_nothing_on_sqlite_alone()
    {
        var first = Schemas.CreatedFor(
            TargetDatabase.Sqlite,
            [],
            Module("external " + OneKey + Seats + Stay("Seat"))
        );

        var second = Schemas.CreatedFor(
            TargetDatabase.Sqlite,
            [first],
            Module(Widening + Seats + Stay("Seat"))
        );

        await Assert.That(second).Contains("external entity Room").And.DoesNotContain("todo");
    }

    // #299: the key of the external entity holds one of the project, whose 'alter' widens what leaves too.
    [Test]
    public async Task What_leaves_over_an_external_key_that_follows_one_of_the_project_waits_for_nothing()
    {
        var first = Schemas.Created([], Module(Mid + RoomOfMid + Billed("Stay") + Stay("Room")));
        var schema = Module("entity Mid { id: Long @primary } " + RoomOfMid + Billed("Hotel"));

        var second = Schemas.Created([first], schema);

        await Assert
            .That(second)
            .Contains(": Long")
            .And.Contains("keep entity Stay")
            .And.DoesNotContain("waits for");

        await Assert.That(Schemas.Created([first, Completed(second)], schema)).IsEmpty();
    }

    // #299: who does what the comments say, and leaves the order as it is, keeps the columns that the tables have.
    [Test]
    [Arguments(Widening, true)]
    [Arguments("external " + TwoKeys, true)]
    [Arguments(Widening, false)]
    public async Task What_a_policy_holds_leaves_before_the_external_key(
        string later,
        bool isThroughAnother
    )
    {
        var held = isThroughAnother ? "slot: Slot" : "room: Room";
        var policy = $"postgres::policy({(isThroughAnother ? "slot" : "room")} == session.at)";
        const string session = "session at: Int; ";

        var first = Schemas.Created(
            [],
            Module(
                session
                    + "external "
                    + OneKey
                    + (isThroughAnother ? Referring : "")
                    + $"entity Ticket {{ id: Int @primary; {held}; rules {{ {policy} }} }}"
            )
        );

        var schema = Module(session + later + "entity Ticket { id: Int @primary }");
        var followed = WithTheComments(TextOf(() => Schemas.Created([first], schema)));
        var state = Schemas.Replayed(first, Completed(followed));

        var kept = isThroughAnother
            ? state.Entities.Single().References.Single()
            : state.Columns.Single();

        await Assert.That(kept.Column).IsEqualTo("room_id");
        await Assert.That(kept.Type).IsEqualTo("Int");
        await Assert.That(kept.Held.Count).IsEqualTo(1);
        await Assert.That(Schemas.Created([first, Completed(followed)], schema)).IsEmpty();
    }

    // #345: what leaves reads the keys of both, and what is new that of one.
    [Test]
    public async Task Two_external_keys_wait_together()
    {
        const string desk = "entity Desk { id: Int @primary; b: Int } ";
        const string desks = "entity Desk { id: Int; b: Int; rules { primary(b, id) } } ";
        const string both =
            "entity Slot { room: Room; desk: Desk; id: Int; rules { primary(room, desk) } }";

        var first = Schemas.Created([], Module("external " + OneKey + "external " + desk + both));

        var schema = Module(
            "external "
                + TwoKeys
                + "external "
                + desks
                + "entity Slot { id: Int @primary } entity Visit { id: Int @primary; desk: Desk }"
        );

        var second = Schemas.Created([first], schema);
        var third = Schemas.Created([first, Completed(second)], schema);

        await Assert
            .That(second)
            .Contains("The key of `Room` waits for `Slot.room`")
            .And.Contains("The key of `Desk` waits for `Slot.desk`")
            .And.DoesNotContain("create entity Visit");

        await Assert.That(third).Contains("create entity Visit").And.DoesNotContain("waits for");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], schema))
            .IsEmpty();
    }

    // A view is as it was, or not there yet, while what it reads waits.
    [Test]
    [Arguments(
        "",
        OutOfKey + Visit + "view Shown { from v in Visit select { v.id } }",
        "create view Shown"
    )]
    [Arguments(
        "view Shown { from s in Slot select { s.id } } view Last { from x in Shown select { x.id } }",
        "entity Slot { main: Room?; id: Int; day: Int; rules { primary(id, day) } } view Shown { from s in Slot select { s.id; n = s.main.b } } view Last { from x in Shown select { x.id } }",
        "s.main.b"
    )]
    public async Task A_view_over_what_waits_comes_with_the_key(
        string view,
        string after,
        string written
    )
    {
        var first = Schemas.Created([], Module("external " + OneKey + InKey + view));
        var schema = Module("external " + TwoKeys + after);

        var second = Schemas.Created([first], schema);
        var third = Schemas.Created([first, Completed(second)], schema);

        await Assert.That(second).DoesNotContain(written);
        await Assert.That(second).Contains("The view `Shown` comes with the key.");
        await Assert.That(third).Contains(written).And.DoesNotContain("waits for");

        await Assert
            .That(Schemas.Created([first, Completed(second), Completed(third)], schema))
            .IsEmpty();
    }

    // The new entity cannot wait, as a reference that stays goes to it now. So nothing can, and no file is written that
    // records other columns of 'Slot.room' than the table has.
    [Test]
    public async Task What_can_neither_wait_nor_leave_in_one_file_is_refused()
    {
        const string bill = "entity Bill { id: Int @primary; of: ";

        var first = Schemas.Created(
            [],
            Module(
                "external " + OneKey + InKey + "entity Hall { id: Int @primary } " + bill + "Hall }"
            )
        );

        var schema = Module("external " + TwoKeys + OutOfKey + Visit + bill + "Visit }");

        var refused = Assert.Throws<InvalidOperationException>(() =>
            Schemas.Created([first], schema)
        );

        await Assert
            .That(refused.Message)
            .Contains("Slot.room is part of the primary key and cannot be kept");
    }

    // What refers to 'Stay' until a 'declare' gives it another target, so that 'Stay' cannot leave before that.
    private static string Billed(string target) =>
        "entity Hotel { id: Int @primary } entity Bill { id: Int @primary; of: " + target + " } ";

    private static string Stay(string target) =>
        "entity Stay { id: Int @primary; to: " + target + " } ";

    // A file that only a person can complete is refused as it is, and the message starts with it.
    private static string TextOf(Func<string> created)
    {
        try
        {
            return created();
        }
        catch (InvalidOperationException refused)
        {
            return refused.Message[..(refused.Message.LastIndexOf('\n') + 1)];
        }
    }

    private static string WithTheComments(string text) =>
        text.Replace("// remove postgres::", "remove postgres::").Replace("// keep ", "keep ");

    private static string Module(string entities) => "module m; " + entities;

    // What a person leaves of a file: no 'todo', be it in a 'run' or of what waits.
    private static string Completed(string text) =>
        string.Join('\n', text.Split('\n').Where(x => x.Trim() != "todo"));
}
