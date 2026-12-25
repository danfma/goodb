using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// One rule says which literal is a value of which type, wherever the literal is written.
public sealed class LiteralTypeTests
{
    [Test]
    [Arguments("String", "a", true)]
    [Arguments("Char", "a", true)]
    [Arguments("Uuid", "0f8fad5b-d9cb-469f-a165-70867728950e", true)]
    [Arguments("DateTime", "2024-01-31T13:45:00Z", true)]
    [Arguments("LocalDateTime", "2024-01-31T13:45:00", true)]
    [Arguments("Date", "2024-01-31", true)]
    [Arguments("Time", "13:45", true)]
    [Arguments("Json", "[1, {}]", true)]
    [Arguments("JsonText", "null", true)]
    [Arguments("Byte", "255", false)]
    [Arguments("Short", "-32768", false)]
    [Arguments("Int", "2147483647", false)]
    [Arguments("Long", "9223372036854775807", false)]
    [Arguments("Float", "-.5", false)]
    [Arguments("Double", "1.5", false)]
    [Arguments("Decimal", "1.5", false)]
    public async Task A_literal_of_the_type_is_one_wherever_it_is_written(
        string type,
        string text,
        bool isQuoted
    )
    {
        var assigned = LiteralTypes.CanBeAssigned(text, isQuoted, GoodbType.From(type));
        var compared = InExpression(text, isQuoted, type);

        await Assert.That(assigned).IsTrue();
        await Assert.That(compared).IsEqualTo(GoodbType.From(type));
    }

    [Test]
    [Arguments("String", "1", false)]
    [Arguments("Char", "ab", true)]
    [Arguments("Uuid", "nope", true)]
    [Arguments("DateTime", "2024-01-31T13:45:00", true)]
    [Arguments("LocalDateTime", "2024-01-31T13:45:00Z", true)]
    [Arguments("Date", "2024-02-30", true)]
    [Arguments("Time", "25:00", true)]
    [Arguments("Json", "{abc}", true)]
    [Arguments("JsonText", "not json", true)]
    [Arguments("Json", "1", false)]
    [Arguments("Bool", "true", true)]
    [Arguments("Bool", "1", false)]
    [Arguments("Byte", "256", false)]
    [Arguments("Int", "1.5", false)]
    [Arguments("Int", "1", true)]
    [Arguments("Float", "340000000000000000000000000000000000000000", false)]
    [Arguments("Decimal", "abc", true)]
    public async Task A_literal_of_another_type_is_none_wherever_it_is_written(
        string type,
        string text,
        bool isQuoted
    )
    {
        var assigned = LiteralTypes.CanBeAssigned(text, isQuoted, GoodbType.From(type));
        var compared = InExpression(text, isQuoted, type);

        await Assert.That(assigned).IsFalse();
        await Assert.That(compared).IsNull();
    }

    // The guide gives a Decimal that is assigned "in quotes or not"; an expression reads a text as no number.
    [Test]
    public async Task Only_what_is_assigned_takes_a_Decimal_in_quotes()
    {
        var assigned = LiteralTypes.CanBeAssigned("2.500", isQuoted: true, GoodbType.Decimal);
        var compared = LiteralTypes.OfText("2.500", GoodbType.Decimal);

        await Assert.That(assigned).IsTrue();
        await Assert.That(compared).IsNull();
    }

    private static GoodbType? InExpression(string text, bool isQuoted, string type) =>
        isQuoted
            ? LiteralTypes.OfText(text, GoodbType.From(type))
            : LiteralTypes.OfNumber(text, GoodbType.From(type));
}
