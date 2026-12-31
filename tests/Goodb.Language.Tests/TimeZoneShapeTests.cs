using System;
using System.Linq;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Mapping;
using Goodb.SourceGeneration.Expressions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

/// <summary>
/// Feature 093: the shape that a name has to have at run time and the list of names that a literal is held to say the
/// same of a name.
/// </summary>
public sealed class TimeZoneShapeTests
{
    private static readonly Regex Shape = new(TimeZoneShape.Pattern, RegexOptions.CultureInvariant);

    [Test]
    public async Task Every_name_of_the_list_has_the_shape()
    {
        await Assert.That(TimeZoneNames.All.Where(x => !Shape.IsMatch(x))).IsEmpty();
    }

    // Those without '/' are written out in the pattern.
    [Test]
    public async Task The_names_without_a_slash_are_those_of_the_list()
    {
        var written = TimeZoneShape
            .Pattern.Substring(
                TimeZoneShape.Pattern.IndexOf("|Cuba|", StringComparison.Ordinal) + 1
            )
            .TrimEnd('$', ')')
            .Split('|')
            .Select(x => x.Replace("[+]", "+", StringComparison.Ordinal));

        await Assert
            .That(written.Order(StringComparer.Ordinal))
            .IsEquivalentTo(
                TimeZoneNames.All.Where(x => !x.Contains('/')).Order(StringComparer.Ordinal)
            );
    }

    [Test]
    [Arguments("-03:00")]
    [Arguments("+3")]
    [Arguments("XYZ+3")]
    [Arguments("<-03>3")]
    [Arguments("America/Nowhere+3")]
    [Arguments("Etc/GMT+13")]
    [Arguments("Etc/GMT-15")]
    [Arguments("EST")]
    [Arguments("BRT")]
    [Arguments("CET")]
    [Arguments("PST8PDT")]
    [Arguments("posix/UTC")]
    [Arguments("right/UTC")]
    [Arguments("RIGHT/UTC")]
    [Arguments("right/America/Sao_Paulo")]
    [Arguments("")]
    public async Task What_is_no_name_has_not_the_shape(string text)
    {
        await Assert.That(Shape.IsMatch(text)).IsFalse();
    }
}
