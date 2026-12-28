using Goodb.Abstractions.Sessions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Core.Tests;

/// <summary>
/// <see cref="SharedPartMismatchException"/> keeps its message when no list item is involved, and names the
/// zero-based position and list parameter when one is.
/// </summary>
public sealed class SharedPartMismatchExceptionTests
{
    private const string PlainMessage =
        "The key given to 'student' of 'school.Enrollment' does not share 'tenant_id' with the row. "
        + "Nothing was written.";

    [Test]
    public async Task Without_a_list_there_is_no_position_and_the_message_stays_plain()
    {
        var failure = new SharedPartMismatchException("school.Enrollment", "student", "tenant_id");

        await Assert.That(failure.Entity).IsEqualTo("school.Enrollment");
        await Assert.That(failure.Reference).IsEqualTo("student");
        await Assert.That(failure.Member).IsEqualTo("tenant_id");
        await Assert.That(failure.Position).IsNull();
        await Assert.That(failure.InnerException).IsNull();
        await Assert.That(failure.Message).IsEqualTo(PlainMessage);
    }

    [Test]
    public async Task When_the_database_found_the_mismatch_there_is_no_position_and_the_message_stays_plain()
    {
        var cause = new InvalidOperationException("database refusal");

        var failure = new SharedPartMismatchException(
            "school.Enrollment",
            "student",
            "tenant_id",
            cause
        );

        await Assert.That(failure.Entity).IsEqualTo("school.Enrollment");
        await Assert.That(failure.Reference).IsEqualTo("student");
        await Assert.That(failure.Member).IsEqualTo("tenant_id");
        await Assert.That(failure.Position).IsNull();
        await Assert.That(failure.InnerException).IsSameReferenceAs(cause);
        await Assert.That(failure.Message).IsEqualTo(PlainMessage);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(42)]
    public async Task For_an_item_of_a_list_the_position_and_parameter_enter_the_message(
        int position
    )
    {
        var failure = new SharedPartMismatchException(
            "roster.Shift",
            "venue",
            "tenant_id",
            position,
            "shifts"
        );

        await Assert.That(failure.Entity).IsEqualTo("roster.Shift");
        await Assert.That(failure.Reference).IsEqualTo("venue");
        await Assert.That(failure.Member).IsEqualTo("tenant_id");
        await Assert.That(failure.Position).IsEqualTo(position);
        await Assert.That(failure.InnerException).IsNull();

        await Assert
            .That(failure.Message)
            .IsEqualTo(
                $"The key given to 'venue' of 'roster.Shift' for item at index {position} "
                    + "does not share 'tenant_id' with the row. Nothing was written. (Parameter 'shifts')"
            );
    }

    [Test]
    public async Task Without_a_parameter_name_the_position_still_enters_the_message()
    {
        var failure = new SharedPartMismatchException("roster.Shift", "venue", "tenant_id", 3);

        await Assert.That(failure.Position).IsEqualTo(3);

        await Assert
            .That(failure.Message)
            .IsEqualTo(
                "The key given to 'venue' of 'roster.Shift' for item at index 3 "
                    + "does not share 'tenant_id' with the row. Nothing was written."
            );
    }

    [Test]
    public async Task A_negative_position_is_refused()
    {
        var error = await Assert
            .That(() =>
                new SharedPartMismatchException("roster.Shift", "venue", "tenant_id", -1, "shifts")
            )
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(error!.ParamName).IsEqualTo("position");
    }
}
