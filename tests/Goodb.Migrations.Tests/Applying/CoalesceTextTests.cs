using Goodb.Migrations.Applying;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Tests.Applying;

/// <summary>#409: what is compared of a <c>COALESCE</c> inside another one, and what is left as it is.</summary>
public sealed class CoalesceTextTests
{
    [Test]
    [Arguments("COALESCE(\"a\", (COALESCE(\"b\", \"c\")))", "COALESCE(\"a\", \"b\", \"c\")")]
    [Arguments(
        "COALESCE((COALESCE(\"a\", \"b\")), \"c\") DESC",
        "COALESCE(\"a\", \"b\", \"c\") DESC"
    )]
    [Arguments(
        "( COALESCE( \"a\" , COALESCE( \"b\" , 0 ) ) ) > 0",
        "( COALESCE( \"a\" , \"b\" , 0 ) ) > 0"
    )]
    [Arguments(
        "COALESCE(\"p\", CAST((COALESCE(\"a\", (COALESCE(\"b\", 1)))) AS numeric))",
        "COALESCE(\"p\", CAST(\"a\" AS numeric), CAST(\"b\" AS numeric), CAST(1 AS numeric))"
    )]
    [Arguments(
        "COALESCE(big, (COALESCE(a, 0))::bigint)",
        "COALESCE(big, CAST(a AS bigint), CAST(0 AS bigint))"
    )]
    [Arguments(
        "COALESCE(mail, (COALESCE(note, 'x'::text))::character varying)",
        "COALESCE(mail, note::character varying, 'x'::character varying)"
    )]
    [Arguments(
        "COALESCE(\"s\".\"mail\", CAST(COALESCE(\"s\".\"note\", 'x'::text) AS varchar))",
        "COALESCE(\"s\".\"mail\", \"s\".\"note\"::varchar, 'x'::varchar)"
    )]
    [Arguments(
        "COALESCE(\"mail\", CAST(COALESCE(lower(\"note\"), \"title\") AS varchar))",
        "COALESCE(\"mail\", CAST(lower(\"note\") AS varchar), \"title\"::varchar)"
    )]
    [Arguments(
        "COALESCE(a, ('x'::text)::character varying)",
        "COALESCE(a, 'x'::character varying)"
    )]
    [Arguments(
        "COALESCE( \"mail\" , CAST(COALESCE( \"note\" , 'x' ) AS varchar) )",
        "COALESCE( \"mail\" , \"note\"::varchar , 'x' )"
    )]
    [Arguments(
        "DO $goodb$ COALESCE(a, COALESCE(b, c)) $goodb$",
        "DO $goodb$ COALESCE(a, b, c) $goodb$"
    )]
    public async Task One_inside_another_is_part_of_it(string sql, string joined)
    {
        await Assert.That(CoalesceText.Joined(sql, DatabaseName.PostgreSql)).IsEqualTo(joined);
    }

    [Test]
    public async Task A_conversion_that_is_around_both_is_not_written_for_each_value()
    {
        const string sql =
            "CAST( COALESCE( \"r\" , CAST( COALESCE( \"a\" , 1.5 ) AS REAL ) ) AS REAL )";

        await Assert
            .That(CoalesceText.Joined(sql, DatabaseName.Sqlite))
            .IsEqualTo("CAST( COALESCE( \"r\" , \"a\" , 1.5 ) AS REAL )");
    }

    [Test]
    [Arguments("COALESCE(a, b) + COALESCE(c, d)")]
    [Arguments("COALESCE(a, COALESCE(b, c) + 1)")]
    [Arguments("COALESCE(a, lower(COALESCE(b, c)))")]
    [Arguments("COALESCE(a, NULLIF(COALESCE(b, c), d))")]
    [Arguments("COALESCE(a, \"f\"('x'::text)::varchar)")]
    [Arguments("COALESCE(a, f ('x'::text)::varchar)")]
    [Arguments("'COALESCE(a, COALESCE(b, c))'")]
    [Arguments("\"COALESCE(a, COALESCE(b, c))\"")]
    [Arguments("x -- COALESCE(a, COALESCE(b, c))")]
    [Arguments("COALESCE(a, COALESCE(b, c)")]
    public async Task What_is_no_value_of_it_is_left(string sql)
    {
        await Assert.That(CoalesceText.Joined(sql, DatabaseName.PostgreSql)).IsEqualTo(sql);
        await Assert.That(CoalesceText.Joined(sql, DatabaseName.Sqlite)).IsEqualTo(sql);
    }

    [Test]
    public async Task A_long_chain_is_one()
    {
        const int links = 512;

        var nested =
            string.Concat(Enumerable.Range(0, links).Select(x => $"COALESCE(c{x}, ("))
            + "z"
            + string.Concat(Enumerable.Repeat("))", links));

        var joined =
            $"COALESCE({string.Concat(Enumerable.Range(0, links).Select(x => $"c{x}, "))}(z))";

        await Assert.That(CoalesceText.Joined(nested, DatabaseName.Sqlite)).IsEqualTo(joined);
    }
}
