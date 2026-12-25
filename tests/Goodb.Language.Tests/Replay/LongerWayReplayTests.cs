using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// The same schemas reached the long way round: created wrong, then renamed, altered, kept and restored.
public sealed class LongerWayReplayTests
{
    [Test]
    public async Task Reaches_two_modules_with_references_and_checks()
    {
        var state = Replayed.State(
            """
            create module plan;

            create entity Room {
              @primary id: Uuid;
              title: Int;
              seats: Int;
              created_at: DateTime?;
            }
            create entity Slot {
              @primary id: Uuid;
              day: String;
              room: Room?;
              @unique(name: "slot_note_key") note: String;
            }
            create entity Participant { @primary id: Uuid; name: String; booking: Slot; }
            create entity Scrap { @primary id: Int; room: Room; }

            create module todo;

            create entity List { @primary id: Int; name: String; }
            create entity Todo { @primary id: Int; title: Int; list: List; }
            """,
            """
            rename module plan to scheduling;
            rename entity scheduling.Room to Resource;
            rename entity scheduling.Slot to Booking;

            alter entity scheduling.Resource {
              rename title to name;
              alter @unique name: String;
              keep seats;
              alter created_at: DateTime;
              add updated_at: DateTime;
              add @check(created_at <= updated_at);
            }

            alter entity scheduling.Booking {
              rename room to resource;
              alter resource: Resource;
              alter day: Int;
              add slot: Int;
              add start_at: DateTime;
              add end_at: DateTime;
              add created_at: DateTime;
              add updated_at: DateTime;
              add @check(created_at <= updated_at);
              add @unique(day, slot, name: "bookings_slot");
              add @check(start_at <= end_at, name: "interval");
              keep note;
            }

            drop entity scheduling.Scrap;

            keep entity todo.Todo;
            keep entity todo.List;
            keep module todo;
            """,
            """
            restore module todo;
            restore entity todo.List;
            restore entity todo.Todo;

            rename entity todo.List to TodoList;
            alter entity todo.TodoList { add done: Bool?; }
            """,
            """
            declare {
              drop entity todo.Todo;
              drop entity todo.TodoList;
              create entity todo.TodoList {
                @primary id: Uuid;
                @unique(name: "todo_list_name_key") name: String;
              }
              create entity todo.Todo {
                @primary id: Uuid;
                @min_length(1) @max_length(200) title: String;
                @check(position >= 0) position: Int;
                done: Bool;
                list: TodoList;
              }
              drop entity scheduling.Participant;
              drop entity scheduling.Booking;
              drop entity scheduling.Resource;
              create @check(created_at <= updated_at) entity scheduling.Resource {
                created_at: DateTime;
                updated_at: DateTime;
                @primary id: Uuid;
                @unique name: String;
              }
            } run { sql { SELECT 1 } }

            create @check(created_at <= updated_at)
            @unique(day, slot, name: "bookings_slot")
            @check(start_at <= end_at, name: "booking_interval")
            entity scheduling.Booking {
              created_at: DateTime;
              updated_at: DateTime;
              @primary id: Uuid;
              resource: Resource;
              day: Int;
              slot: Int;
              start_at: DateTime;
              end_at: DateTime;
            }
            create entity scheduling.Participant { @primary id: Uuid; booking: Booking; name: String; }

            alter entity scheduling.Booking {
              remove @unique(day, slot, name: "bookings_slot");
              add @unique(day, slot, name: "bookings_day_slot_key");
              remove @check(name: "booking_interval");
              add @check(start_at <= end_at, name: "booking_interval_check");
            }
            """
        );

        var difference = RepositorySchemaReplayTests.Difference(
            "tests/Goodb.FunctionalTests",
            state.Modules
        );

        await Assert.That(difference).IsEqualTo("");
    }

    // Without 'declare': every entity keeps its rows, and its place, from the first migration to the last.
    [Test]
    public async Task Reaches_mapped_names_defaults_and_keys_without_recreating()
    {
        var state = Replayed.State(
            """
            create module draft;

            create entity Memo {
              created_at: DateTime;
              updated_at: DateTime?;
              @primary id: Uuid;
              heading: String?;
              body: String?;
              writer: String;
            }
            create entity Label { @primary id: Uuid; name: String; extra: Int; }
            create entity Hyperlink { @primary id: Uuid; url: String; }
            create entity Customer { @primary id: Int; nickname: String?; }
            create @table("purchases_old")
            entity Purchase {
              created_at: DateTime;
              updated_at: DateTime;
              @primary id: Int;
              customer: Customer;
              db: Int;
            }
            create entity Order {
              @primary @generated id: Long;
              created_at: String?;
              @default("new") status: String;
              priority: Int;
              @default(false) visible: Bool;
              version: Int;
              overwrite: Bool;
            }
            """,
            """
            alter @schema("public") module draft;
            rename module draft to edge;
            rename entity edge.Memo to Note;
            rename entity edge.Label to Tag;
            rename entity edge.Hyperlink to Link;
            rename entity edge.Customer to Buyer;
            alter @table("tb_buyers", schema: "legacy") entity edge.Buyer;

            alter entity edge.Note {
              alter updated_at: DateTime;
              rename heading to title;
              alter @column("note_title") title: String?;
              alter @max_length(4000) body: String = "";
              rename writer to author;
              alter @min_length(3) @max_length(30) @regex("^[a-z0-9_]+$") author: String;
              add @concurrency version: Int;
              add @check(created_at <= updated_at);
              add @unique(author, body, name: "note_author_body");
            }

            alter entity edge.Tag { alter @unique name: String; keep extra; }
            alter entity edge.Link { alter @default("https://example.com/#top") url: String; }
            alter entity edge.Buyer { drop nickname; }

            alter @table("tb_purchases") entity edge.Purchase {
              rename customer to buyer;
              alter @column("buyer_ref") buyer: Buyer;
              keep db;
              add @check(created_at <= updated_at);
            }

            alter entity edge.Order {
              alter @default("open") status: String;
              alter @default(-1) priority: Int;
              alter @default(true) visible: Bool;
              alter @concurrency version: Int;
              alter @default(std::now()) created_at: DateTime;
              keep overwrite;
            }

            create entity edge.Invoice { stamped_at: DateTime?; cents: Long; @primary id: Uuid; }
            create entity edge.Ledger { @primary id: Long; }
            create @unique(ledger, code)
            entity edge.LedgerLine {
              @primary id: Long;
              ledger: Ledger;
              group: Int;
              position: Int;
              code: String;
            }
            """,
            """
            module edge;
            alter entity Purchase { restore db: String?; alter db: String; }
            alter entity Order { restore overwrite: Bool; }
            keep entity Link;
            restore entity Link;
            """
        );

        var difference = RepositorySchemaReplayTests.Difference(
            "tooling/grammar/fixtures",
            state.Modules
        );

        await Assert.That(difference).IsEqualTo("");
    }
}
