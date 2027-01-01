using Goodb.Migrations.Recording;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>What a person is shown before a migration with other SQL is accepted (#408).</summary>
public sealed class StatementDifferencesTests
{
    [Test]
    [Arguments("A;\nB;", "A;\nB;", "")]
    [Arguments("A;\nB;\nC;\nD;\nE;", "A;\nX;\nC;\nD;\nY;", "B>X E>Y")]
    [Arguments("A;", "A;\nB;", ">B")]
    [Arguments("A;\nB;", "B;", "A>")]
    [Arguments("A;\nB;", "B;\nA;", "A> >A")]
    [Arguments("", "A;", ">A")]
    [Arguments("A;\nB;\nC;", "A;\nX;\nY;\nC;", "B>X,Y")]
    public async Task Every_place_that_differs_is_given_and_nothing_else(
        string applied,
        string ofFile,
        string expected
    )
    {
        var said = StatementDifferences
            .Between(applied, ofFile)
            .Select(x => $"{string.Join(',', x.Applied)}>{string.Join(',', x.OfFile)}");

        await Assert.That(string.Join(' ', said)).IsEqualTo(expected);
    }
}
