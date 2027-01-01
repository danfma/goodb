using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A <c>null</c> beside a value in the own parts of one optional reference is <c>ORM636</c> at the <c>null</c> (#116): the
/// <c>CHECK</c> of the table takes the reference whole or not at all.
/// </summary>
public sealed class HalfMissingReferenceTests
{
    private const string Schema = """
        module app

        entity Seat {
          row: Int
          col: Int

          rules { primary(row, col) }
        }

        entity Desk {
          id: Int @primary
          floor: Int
          row: Int
          col: Int

          rules { unique(floor, row, col) }
        }

        entity Booking {
          id: Int @primary
          floor: Int
          number: Int
          spare: Int?
          seat: Seat?
          desk: Desk? by (floor shared, row, col)
        }

        entity Ticket {
          id: Int @primary
          seat: Seat
        }

        entity Printout {
          id: Int @primary @generated
          seat: Seat?
        }

        record Place { row: Int; col: Int; spare: Int? }

        """;

    [Test]
    [Arguments(
        "insert Booking b { b.id = id; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = 1 }"
    )]
    [Arguments(
        "insert Booking b { b.id = id; b.floor = 1; b.number = 1; b.seat.row = p; b.seat.col = null }"
    )]
    [Arguments("insert Printout b { overwrite b.id = id; b.seat.row = null; b.seat.col = p }")]
    [Arguments("update Booking b where b.id == id set { b.seat.row = null; b.seat.col = 1 }")]
    [Arguments("update Booking b where b.id == id set { b.seat.row = null; b.seat.col = (p) }")]
    [Arguments(
        "update Booking b where b.id == id set { b.seat.row = null; b.seat.col = b.number + 1 }"
    )]
    [Arguments("update Booking b where b.id == id set { b.desk.row = null; b.desk.col = p }")]
    [Arguments(
        "update Booking b matched by b.id == id { b.seat.row = null; b.seat.col = p } else insert { b.floor = 1; b.number = 1 }"
    )]
    [Arguments(
        "update Booking b matched by b.id == id { b.seat.row = null; b.seat.col = p } else insert same { b.floor = 1; b.number = 1 }"
    )]
    [Arguments(
        "update Booking b matched by b.id == id { b.number = 1 } else insert { b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = p }"
    )]
    [Arguments(
        "insert Booking b matched by b.id { b.id = id; b.floor = 1; b.number = 1 } else update { b.seat.row = null; b.seat.col = p }"
    )]
    [Arguments(
        "insert Booking b matched by b.id { b.id = id; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = p } else update same"
    )]
    [Arguments(
        "insert Booking b matched by b.id { b.id = id; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = o } else update same { b.seat.col = p }"
    )]
    [Arguments(
        "insert Booking b matched by b.id { b.id = id; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = 1 } else update same { b.seat.col = 2 }"
    )]
    [Arguments(
        "insert Booking b from x in places { b.id = x.row; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = x.col }"
    )]
    [Arguments(
        "with n = (insert Booking x { x.id = id; x.floor = 1; x.number = 1 } returning x.number); update Booking b where b.id == id set { b.seat.row = null; b.seat.col = n }"
    )]
    public async Task A_null_beside_a_value_is_told_once_at_the_null(string statement)
    {
        var source = Unit(statement);
        var errors = ErrorsOf(source);

        await Assert.That(errors.Select(x => x.Id)).IsEquivalentTo(["ORM636"]);

        var at = source.IndexOf("null", Schema.Length, StringComparison.Ordinal);

        await Assert.That(errors[0].Location.SourceSpan.Start).IsBetween(at - 1, at);
    }

    [Test]
    public async Task The_message_names_both_parts_and_what_to_write()
    {
        var errors = ErrorsOf(
            Unit("update Booking b where b.id == id set { b.seat.row = null; b.seat.col = 1 }")
        );

        await Assert
            .That(errors.Single().GetMessage(null))
            .IsEqualTo(
                "'seat' is there whole or not at all, and 'b.seat.row' is null beside the value of 'b.seat.col'; "
                    + "give every own part a value, or write 'b.seat = null'"
            );
    }

    // The 'null' is right where it is written, so what helps is a value beside the one that overrides the copy.
    [Test]
    public async Task A_null_that_same_copies_beside_a_value_says_where_to_write_the_other()
    {
        var errors = ErrorsOf(
            Unit(
                "insert Booking b matched by b.id { b.id = id; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = null } else update same { b.seat.col = 2 }"
            )
        );

        await Assert
            .That(errors.Single().GetMessage(null))
            .IsEqualTo(
                "'seat' is there whole or not at all, and 'b.seat.row' is null beside the value of 'b.seat.col'; "
                    + "'same' copies that null, so give 'b.seat.row' a value too in the block of 'same'"
            );
    }

    [Test]
    [Arguments("{ b.seat.row = 1; b.seat.col = 2 }")]
    [Arguments("{ b.seat = null }")]
    public async Task What_the_message_advises_builds(string block)
    {
        var errors = ErrorsOf(
            Unit(
                $"insert Booking b matched by b.id {{ b.id = id; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = null }} else update same {block}"
            )
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task A_null_in_parentheses_is_no_value_of_the_language()
    {
        var errors = ErrorsOf(
            Unit("update Booking b where b.id == id set { b.seat.row = (null); b.seat.col = 1 }")
        );

        await Assert
            .That(errors.Single().GetMessage(null))
            .Contains("'null' is a value only where one is assigned");
    }

    // The reader of the record is the one that refuses it: nothing else is said of the record, nor of who reads it.
    [Test]
    public async Task A_shared_part_in_a_record_is_told_once()
    {
        const string Keyed = """
            record Wish { id: Int; desk: Desk by (floor shared, row, col) }

            mutation m(wishes: List<Wish>) {
              insert Booking b from w in wishes {
                b.id = w.id; b.floor = w.id; b.number = 1; b.desk = w.desk
              }
            }
            """;

        await Assert.That(ErrorsOf(Schema + Keyed).Select(x => x.Id)).IsEquivalentTo(["ORM633"]);
    }

    [Test]
    // All of them missing, in parts or whole.
    [Arguments("b.seat.row = null; b.seat.col = null")]
    [Arguments("b.seat = null")]
    // The shared part is a member of the row, and has a value.
    [Arguments("b.floor = 1; b.desk.row = null; b.desk.col = null")]
    // What only the call knows.
    [Arguments("b.seat.row = null; b.seat.col = o")]
    [Arguments("b.seat.row = null; b.seat.col = (o)")]
    [Arguments("b.seat.row = null; b.seat.col = b.spare")]
    [Arguments("b.seat.row = null; b.seat.col = b.number > 1 ? 1 : null")]
    [Arguments("b.seat.row = null; b.seat.col = o ?? 1")]
    [Arguments("b.seat.row = null; b.seat.col = (o ?? 1) + 1")]
    [Arguments("b.seat.row = o; b.seat.col = 1")]
    // Two references are two.
    [Arguments("b.seat.row = null; b.seat.col = null; b.desk.row = 1; b.desk.col = 1")]
    public async Task What_may_be_whole_is_not_told(string assignments)
    {
        var errors = ErrorsOf(Unit($"update Booking b where b.id == id set {{ {assignments} }}"));

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task A_member_of_an_item_that_may_be_missing_is_not_told()
    {
        var errors = ErrorsOf(
            Unit(
                "insert Booking b from x in places { b.id = x.row; b.floor = 1; b.number = 1; b.seat.row = null; b.seat.col = x.spare }"
            )
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task A_required_reference_keeps_its_own_error()
    {
        var errors = ErrorsOf(
            Unit("update Ticket b where b.id == id set { b.seat.row = null; b.seat.col = 1 }")
        );

        await Assert
            .That(errors.Single().GetMessage(null))
            .IsEqualTo("'seat' is required, and 'null' is a missing value");
    }

    private static string Unit(string statement)
    {
        var parameters = new[]
        {
            ("id", "Int"),
            ("p", "Int"),
            ("o", "Int?"),
            ("places", "List<Place>"),
        };

        var used = parameters.Where(x => Regex.IsMatch(statement, $@"(?<![.\w]){x.Item1}\b"));

        return Schema
            + $"mutation m({string.Join(", ", used.Select(x => $"{x.Item1}: {x.Item2}"))}) {{ {statement} }}";
    }

    private static IReadOnlyList<Diagnostic> ErrorsOf(string source) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", source))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error),
        ];
}
