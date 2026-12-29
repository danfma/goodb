using System.Globalization;
using Goodb.Abstractions.Mapping;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Core.Tests;

/// <summary>079: the digits after the point that a column holds.</summary>
public sealed class DecimalPlacesTests
{
    // Zeros at the end do not count, so a value of a larger scale is looked at digit by digit.
    [Test]
    [Arguments("1.23", 2)]
    [Arguments("1.2300", 2)]
    [Arguments("-1.2300", 2)]
    [Arguments("0.0000000000000000000000000000", 0)]
    [Arguments("1.0000000000000000000000000000", 0)]
    [Arguments("7.9228162514264337593543950330", 27)]
    [Arguments("79228162514264337593543950335", 0)]
    public async Task A_value_within_them_is_given_back_as_it_is(string written, int places)
    {
        var value = decimal.Parse(written, CultureInfo.InvariantCulture);

        var held = DecimalPlaces.Within(value, places, "Product.price", "Decimal");

        await Assert.That(held).IsEqualTo(value);
        await Assert.That(held.Scale).IsEqualTo(value.Scale);
    }

    [Test]
    [Arguments("1.239", 2, 3)]
    [Arguments("-1.2350", 2, 3)]
    [Arguments("1.5", 0, 1)]
    [Arguments("0.0000000000000000000000000001", 27, 28)]
    [Arguments("7.9228162514264337593543950335", 2, 28)]
    public async Task A_value_of_more_is_refused_without_being_said(
        string written,
        int places,
        int digits
    )
    {
        var value = decimal.Parse(written, CultureInfo.InvariantCulture);

        await Assert
            .That(() => DecimalPlaces.Within(value, places, "Product.price", "Decimal(28, 2)"))
            .Throws<ArgumentException>()
            .WithMessage(
                $"Product.price is Decimal(28, 2), which holds {places} digits after the point, and the value has "
                    + $"{digits}: round it first."
            );
    }

    [Test]
    public async Task A_missing_value_is_within_them() =>
        await Assert.That(DecimalPlaces.Within(null, 2, "Product.price", "Decimal")).IsNull();
}
