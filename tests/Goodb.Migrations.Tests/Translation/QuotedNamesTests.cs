using System.Collections.Generic;
using Goodb.Migrations.Changes;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>The quoted names of a text of SQL, which its literals only look like.</summary>
public sealed class QuotedNamesTests
{
    [Test]
    [Arguments("'say \"hi\"' = \"name\"", "name")]
    [Arguments("'it''s \"x\"' <> \"y\"", "y")]
    [Arguments("\"o'brien\" = 'a \"b\"' AND \"z\" > 0", "o'brien,z")]
    [Arguments("\"a\"\"b\" = 'x'", "a\"b")]
    public async Task The_names_of_a_text_are_those_outside_its_literals(string sql, string names)
    {
        await Assert.That(string.Join(",", QuotedNames.In(sql))).IsEqualTo(names);
    }

    [Test]
    [Arguments("'say \"name\"' = \"name\"", "'say \"name\"' = \"next\"")]
    [Arguments("'it''s \"name\"' <> \"name\"", "'it''s \"name\"' <> \"next\"")]
    [Arguments(
        "\"o'brien\" = \"name\" OR 'x' = \"name\"",
        "\"o'brien\" = \"next\" OR 'x' = \"next\""
    )]
    public async Task A_rename_passes_over_the_literals(string sql, string renamed)
    {
        var names = new Dictionary<string, string> { ["name"] = "next" };

        await Assert.That(QuotedNames.Renamed(sql, names)).IsEqualTo(renamed);
    }

    [Test]
    public async Task A_rename_unescapes_and_escapes_double_quotes_in_identifiers()
    {
        var names = new Dictionary<string, string> { ["a\"b"] = "c\"d" };

        await Assert
            .That(QuotedNames.Renamed("\"a\"\"b\" = 'a\"\"b'", names))
            .IsEqualTo("\"c\"\"d\" = 'a\"\"b'");
    }
}
