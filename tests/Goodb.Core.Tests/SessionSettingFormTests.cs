using Goodb.Abstractions.Sessions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Core.Tests;

// Feature 067: an application that sets the values itself has to write them as these, since the texts are compared as
// they are. The guide on multi-tenancy shows this table.
public sealed class SessionSettingFormTests
{
    private const string Name = "app.value";

    private static readonly DateTime Moment = new(2026, 12, 27, 8, 5, 0, DateTimeKind.Utc);

    [Test]
    public async Task Each_type_has_the_form_that_the_guide_shows()
    {
        SessionSetting[] settings =
        [
            SessionSetting.Of(Name, "acme"),
            SessionSetting.Of(Name, 'a'),
            SessionSetting.Of(Name, true),
            SessionSetting.Of(Name, -42L),
            SessionSetting.Of(Name, 1.5f),
            SessionSetting.Of(Name, 1E+20),
            SessionSetting.Of(Name, 1.50m),
            SessionSetting.Of(Name, new Guid("0199C1A0-1111-7000-8000-000000000ABC")),
            SessionSetting.Of(Name, new DateOnly(2026, 12, 27)),
            SessionSetting.Of(Name, new TimeOnly(8, 5)),
            SessionSetting.Instant(Name, Moment),
            SessionSetting.LocalDateTime(
                Name,
                DateTime.SpecifyKind(Moment, DateTimeKind.Unspecified)
            ),
        ];

        string[] forms =
        [
            "acme",
            "a",
            "true",
            "-42",
            "1.5",
            "1E+20",
            "1.50",
            "0199c1a0-1111-7000-8000-000000000abc",
            "2026-12-27",
            "08:05:00.000000",
            "2026-12-27T08:05:00.000000Z",
            "2026-12-27T08:05:00.000000",
        ];

        await Assert
            .That(string.Join('|', settings.Select(x => x.Value)))
            .IsEqualTo(string.Join('|', forms));
    }
}
