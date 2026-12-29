using Goodb.Abstractions.Sessions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Core.Tests;

/// <summary>
/// <see cref="DuplicateKeyInListException"/> exposes the entity, key members, optional position and database cause,
/// and formats its message without any data value.
/// </summary>
public sealed class DuplicateKeyInListExceptionTests
{
    [Test]
    public async Task Without_a_position_the_message_names_entity_members_and_parameter()
    {
        var cause = new InvalidOperationException("database refusal");

        var failure = new DuplicateKeyInListException(
            "whole_keys.Booking",
            ["tenant_id", "id"],
            position: null,
            parameter: "arrivals",
            innerException: cause
        );

        await Assert.That(failure.Entity).IsEqualTo("whole_keys.Booking");
        await Assert.That(failure.Members).IsEquivalentTo(["tenant_id", "id"]);
        await Assert.That(failure.Position).IsNull();
        await Assert.That(failure.InnerException).IsSameReferenceAs(cause);

        await Assert
            .That(failure.Message)
            .IsEqualTo(
                "The key (tenant_id, id) of 'whole_keys.Booking' appears more than once in the list. "
                    + "Nothing was written. (Parameter 'arrivals')"
            );
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(42)]
    public async Task With_a_position_the_message_names_the_second_item_index(int position)
    {
        var cause = new InvalidOperationException("database refusal");

        var failure = new DuplicateKeyInListException(
            "roster.Shift",
            ["code"],
            position,
            "shifts",
            cause
        );

        await Assert.That(failure.Entity).IsEqualTo("roster.Shift");
        await Assert.That(failure.Members).IsEquivalentTo(["code"]);
        await Assert.That(failure.Position).IsEqualTo(position);
        await Assert.That(failure.InnerException).IsSameReferenceAs(cause);

        await Assert
            .That(failure.Message)
            .IsEqualTo(
                $"The key (code) of 'roster.Shift' appears more than once in the list (second item at index {position}). "
                    + "Nothing was written. (Parameter 'shifts')"
            );
    }

    [Test]
    public async Task Without_a_parameter_name_the_suffix_is_omitted()
    {
        var failure = new DuplicateKeyInListException("roster.Shift", ["id"], position: 3);

        await Assert.That(failure.Position).IsEqualTo(3);

        await Assert
            .That(failure.Message)
            .IsEqualTo(
                "The key (id) of 'roster.Shift' appears more than once in the list (second item at index 3). "
                    + "Nothing was written."
            );
    }

    [Test]
    public async Task Mutating_the_passed_members_list_does_not_change_the_exception()
    {
        var source = new List<string> { "tenant_id", "id" };
        var failure = new DuplicateKeyInListException("whole_keys.Booking", source);
        source[0] = "changed";

        await Assert.That(failure.Members).IsEquivalentTo(["tenant_id", "id"]);
    }

    [Test]
    public async Task A_negative_position_is_refused()
    {
        var error = await Assert
            .That(() => new DuplicateKeyInListException("roster.Shift", ["id"], -1, "shifts"))
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(error!.ParamName).IsEqualTo("position");
    }

    [Test]
    public async Task Empty_or_missing_members_and_entity_are_refused()
    {
        await Assert
            .That(() => new DuplicateKeyInListException(" ", ["id"]))
            .Throws<ArgumentException>();

        await Assert
            .That(() => new DuplicateKeyInListException("roster.Shift", []))
            .Throws<ArgumentException>();

        await Assert
            .That(() => new DuplicateKeyInListException("roster.Shift", ["id", " "]))
            .Throws<ArgumentException>();
    }
}
