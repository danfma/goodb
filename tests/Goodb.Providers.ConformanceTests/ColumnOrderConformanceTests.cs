using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Ordered;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The order of the columns is the schema's: tables created by hand, with their columns in another order and with one
/// that the schema does not declare, are read and written like the ones Goodb creates.
/// </summary>
public sealed class ColumnOrderConformanceTests
{
    [Test]
    [Arguments(
        "postgres",
        "CREATE SCHEMA ordered;",
        "ordered.maker",
        "ordered.piece",
        "ordered.mark"
    )]
    [Arguments("sqlite", "", "\"ordered.maker\"", "\"ordered.piece\"", "\"ordered.mark\"")]
    public async Task Whole_entities_are_read_in_the_order_of_the_schema(
        string provider,
        string setup,
        string maker,
        string piece,
        string mark
    )
    {
        await using var harness = await HandMade(provider, setup, maker, piece, mark);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddMaker(1, "Ana");
        await session.AddMaker(2, "Bia");

        await session.AddPiece(10, "First", "A-1", 100, 1, 2);
        await session.AddPieceQuietly(11, "Second", "B-2", 200, 2);
        await session.AddMark(1, "rare", 10);

        var all = await session.AllPieces().ToListAsync();

        await Assert
            .That(all.Select(Describe))
            .IsEquivalentTo(["10|First||A-1|100|1|2", "11|Second||B-2|200|2|"]);

        var page = await session.FirstPieces(2).ToListAsync();

        await Assert
            .That(page.Select(Describe))
            .IsEquivalentTo(["11|Second||B-2|200|Bia||", "10|First||A-1|100|Ana|Bia|rare"]);
    }

    [Test]
    [Arguments(
        "postgres",
        "CREATE SCHEMA ordered;",
        "ordered.maker",
        "ordered.piece",
        "ordered.mark"
    )]
    [Arguments("sqlite", "", "\"ordered.maker\"", "\"ordered.piece\"", "\"ordered.mark\"")]
    public async Task Each_write_returns_the_entity_in_the_order_of_the_schema(
        string provider,
        string setup,
        string maker,
        string piece,
        string mark
    )
    {
        await using var harness = await HandMade(provider, setup, maker, piece, mark);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddMaker(1, "Ana");
        await session.AddMaker(2, "Bia");

        var added = await session.AddPiece(10, "First", "A-1", 100, 1, 2);

        await Assert.That(Describe(added)).IsEqualTo("10|First||A-1|100|1|2");

        var retitled = await session.RetitlePiece(10, "Renamed");

        await Assert.That(Describe(retitled!)).IsEqualTo("10|Renamed|retitled|A-1|100|1|2");

        var put = await session.PutPiece(12, "Put", "A-1", 1, 1);

        await Assert.That(Describe(put)).IsEqualTo("10|Put|retitled|A-1|100|1|2");

        var putAnew = await session.PutPiece(13, "Third", "C-3", 300, 1);

        await Assert.That(Describe(putAnew)).IsEqualTo("13|Third||C-3|300|1|");

        var kept = await session.KeepPiece(14, "Ignored", "C-3", 1, 1);
        var keptAnew = await session.KeepPiece(15, "Fourth", "D-4", 400, 2);

        await Assert.That(kept).IsNull();
        await Assert.That(Describe(keptAnew!)).IsEqualTo("15|Fourth||D-4|400|2|");

        var removed = await session.RemovePiece(13);

        await Assert.That(Describe(removed!)).IsEqualTo("13|Third||C-3|300|1|");

        // What the schema does not declare keeps what the database gave it.
        await Assert
            .That(await harness.RowsAsync($"SELECT DISTINCT extra FROM {piece}"))
            .IsEquivalentTo(["theirs"]);
    }

    // Every table has its columns in another order than the schema, and the two wide ones a column of their own.
    private static async Task<ProviderHarness> HandMade(
        string provider,
        string setup,
        string maker,
        string piece,
        string mark
    )
    {
        var harness = await ProviderHarness.CreateEmptyAsync(provider);

        try
        {
            await harness.ExecuteAsync(
                $"""
                {setup}
                CREATE TABLE {maker} (extra text DEFAULT 'theirs', name text NOT NULL, id integer PRIMARY KEY);
                CREATE TABLE {piece} (
                  editor_id integer, extra text DEFAULT 'theirs', pages integer NOT NULL, code text NOT NULL UNIQUE,
                  maker_id integer NOT NULL, note text, id integer PRIMARY KEY, title text NOT NULL);
                CREATE TABLE {mark} (piece_id integer NOT NULL, label text NOT NULL, id integer PRIMARY KEY);
                """
            );

            return harness;
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }
    }

    private static string Describe(FirstPiecesResult piece) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{piece.Id}|{piece.Title}|{piece.Note}|{piece.Code}|{piece.Pages}|{piece.Maker.Name}|{piece.Editor?.Name}|{string.Join(",", piece.Marks.Select(x => x.Label))}"
        );

    private static string Describe(Piece piece) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{piece.Id}|{piece.Title}|{piece.Note}|{piece.Code}|{piece.Pages}|{piece.Maker.Id}|{piece.Editor?.Id}"
        );
}
