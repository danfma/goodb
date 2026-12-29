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
              id: Uuid @primary;
              title: Char;
              seats: Int;
              created_at: DateTime?;
            }
            create entity Slot {
              id: Uuid @primary;
              day: Short;
              room: Room?;
              note: String @unique(name: "slot_note_key");
            }
            create entity Participant { id: Uuid @primary; name: String; booking: Slot; }
            create entity Scrap { id: Int @primary; room: Room; }

            create module todo;

            create entity List { id: Int @primary; name: String; }
            create entity Todo { id: Int @primary; title: Int; list: List; }
            """,
            """
            rename module plan to scheduling;
            rename entity scheduling.Room to Resource;
            rename entity scheduling.Slot to Booking;

            alter entity scheduling.Resource {
              rename title to name;
              alter name: String @unique;
              keep seats;
              alter created_at: DateTime;
              add updated_at: DateTime;
              add check(created_at <= updated_at);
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
              add check(created_at <= updated_at);
              add unique(day, slot, name: "bookings_slot");
              add check(start_at <= end_at, name: "interval");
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
                id: Uuid @primary;
                name: String @unique(name: "todo_list_name_key");
              }
              create entity todo.Todo {
                id: Uuid @primary;
                title: String @min_length(1) @max_length(200);
                position: Int @check(position >= 0);
                done: Bool;
                list: TodoList;
              }
              drop entity scheduling.Participant;
              drop entity scheduling.Booking;
              drop entity scheduling.Resource;
              create entity scheduling.Resource {
                created_at: DateTime;
                updated_at: DateTime;
                id: Uuid @primary;
                name: String @unique;

                rules {
                  check(created_at <= updated_at);
                }
              }
            } run { sql { SELECT 1 } }

            create
            entity scheduling.Booking {
              created_at: DateTime;
              updated_at: DateTime;
              id: Uuid @primary;
              resource: Resource;
              day: Int;
              slot: Int;
              start_at: DateTime;
              end_at: DateTime;

              rules {
                check(created_at <= updated_at);
                unique(day, slot, name: "bookings_slot");
                check(start_at <= end_at, name: "booking_interval");
              }
            }
            create entity scheduling.Participant { id: Uuid @primary; booking: Booking; name: String; }

            alter entity scheduling.Booking {
              remove unique(day, slot, name: "bookings_slot");
              add unique(day, slot, name: "bookings_day_slot_key");
              remove check(name: "booking_interval");
              add check(start_at <= end_at, name: "booking_interval_check");
            }

            create module notebook;
            create session tenant_id: Uuid;
            create
            entity notebook.Note { id: Uuid @primary; tenant_id: Uuid; body: String; rules { postgres::policy(tenant_id == session::tenant_id); } }
            """
        );

        var difference = SchemaTables.Difference("tests/Goodb.FunctionalTests", state.Modules);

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
              id: Uuid @primary;
              heading: String?;
              body: String?;
              writer: String;
            }
            create entity Label { id: Uuid @primary; name: String; extra: Int; }
            create entity Hyperlink { id: Uuid @primary; url: String; }
            create entity Customer { id: Int @primary; nickname: String?; }
            create @table("purchases_old")
            entity Purchase {
              created_at: DateTime;
              updated_at: DateTime;
              id: Int @primary;
              customer: Customer;
              db: Char;
            }
            create entity Order {
              id: Long @primary @generated;
              created_at: DateTime?;
              status: String @default("new");
              priority: Int;
              visible: Bool @default(false);
              version: Int;
              overwrite: Bool;
            }
            """,
            """
            alter module draft @schema("public");
            rename module draft to edge;
            rename entity edge.Memo to Note;
            rename entity edge.Label to Tag;
            rename entity edge.Hyperlink to Link;
            rename entity edge.Customer to Buyer;
            alter @table("tb_buyers", schema: "legacy") entity edge.Buyer;

            alter entity edge.Note {
              alter updated_at: DateTime;
              rename heading to title;
              alter title: String? @column("note_title");
              alter body: String @max_length(4000) = "";
              rename writer to author;
              alter author: String @min_length(3) @max_length(30) @regex("^[a-z0-9_]+$");
              add version: Int @concurrency;
              add check(created_at <= updated_at);
              add unique(author, body, name: "note_author_body");
            }

            alter entity edge.Tag { alter name: String @unique; keep extra; }
            alter entity edge.Link { alter url: String @default("https://example.com/#top"); }
            alter entity edge.Buyer { drop nickname; }

            alter @table("tb_purchases") entity edge.Purchase {
              rename customer to buyer;
              alter buyer: Buyer @column("buyer_ref");
              keep db;
              add check(created_at <= updated_at);
            }

            alter entity edge.Order {
              alter status: String @default("open");
              alter priority: Int @default(-1);
              alter visible: Bool @default(true);
              alter version: Int @concurrency;
              alter created_at: DateTime @default(std::now());
              keep overwrite;
            }

            create entity edge.Invoice { stamped_at: DateTime?; cents: Long; id: Uuid @primary; }
            create entity edge.Ledger { id: Long @primary; }
            create
            entity edge.LedgerLine {
              id: Long @primary;
              ledger: Ledger;
              group: Int;
              position: Int;
              code: String;

              rules {
                unique(ledger, code);
              }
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

        var difference = SchemaTables.Difference("tooling/grammar/fixtures", state.Modules);

        await Assert.That(difference).IsEqualTo("");
    }
}
