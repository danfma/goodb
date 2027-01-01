using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>The members of a date and of a time on a wall, and the time on a wall at an instant (093).</summary>
internal sealed class MomentTranslator(PredicateScope scope, PredicateTranslator expressions)
{
    /// <summary>A member of a value, or null after reporting that a value of its type has none of that name.</summary>
    public Operand? Member(Operand receiver, MethodShape member, LocationInfo location)
    {
        if (receiver.Type.Name == "DateTime")
        {
            scope.Report(DiagnosticDescriptors.InstantWithoutZone, location, member.Name);

            return null;
        }

        if (MethodCatalog.PropertiesOf(receiver.Type.Name).All(x => x.Name != member.Name))
        {
            var owners = MethodCatalog.OfDate.Contains(member)
                ? "a LocalDateTime or a Date"
                : "a LocalDateTime";

            scope.Invalid(
                location,
                $"'{member.Name}' is a member of {owners}, not of a {receiver.TypeName}"
            );

            return null;
        }

        return new Operand(
            new MomentPartExpr(receiver.Sql, member.Part!.Value),
            GoodbType.From(member.Result!)
        )
        {
            Absence = receiver.Absence,
        };
    }

    /// <summary>What the clocks of a zone show at an instant; missing where either is.</summary>
    public Operand? InZone(InZoneExpression expression)
    {
        var instant = expressions.Translate(expression.Instant, GoodbType.DateTime);
        var zone = Zone(expression.Zone);

        if (instant is null || zone is null)
        {
            return null;
        }

        if (instant.Type != GoodbType.DateTime)
        {
            scope.Invalid(
                expression.Location,
                $"'in zone' takes a DateTime, not a {instant.TypeName}"
            );

            return null;
        }

        return new Operand(
            new InZoneExpr(instant.Sql, zone.Sql, IsJudged(zone)),
            GoodbType.From("LocalDateTime")
        )
        {
            Absence = instant.Absence | zone.Absence,
        };
    }

    /// <summary>The instant at which the clocks of a zone show a date and a time; missing where any of them is (109).</summary>
    public Operand? InstantOfPlace(FunctionExpression call)
    {
        var day = Part(call, 0, MethodCatalog.MomentMember("date")!);
        var time = Part(call, 1, MethodCatalog.MomentMember("time")!);
        var zone = Zone(call.Arguments[2]);

        if (day is null || time is null || zone is null)
        {
            return null;
        }

        return new Operand(
            new InstantOfPlaceExpr(day.Sql, time.Sql, zone.Sql, IsJudged(zone)),
            LanguageFunctions.InstantOfPlace.Result
        )
        {
            Absence = day.Absence | time.Absence | zone.Absence,
        };
    }

    // The day or the time, which has the type of the member of a LocalDateTime that gives it.
    private Operand? Part(FunctionExpression call, int place, MethodShape member)
    {
        var written = call.Arguments[place];
        var type = GoodbType.From(member.Result!);

        // It stays in the SQL, which then says its type.
        if (InText(written, type) is { } sql)
        {
            return new Operand(sql, type) { IsLiteral = true };
        }

        if (expressions.Translate(written, type) is not { } value)
        {
            return null;
        }

        if (value.Type == type)
        {
            return value;
        }

        var advice = value.Type.Name switch
        {
            "DateTime" =>
                $"; write '({PathOf(written)} in zone tz).{member.Name}', with the zone that is meant",
            "LocalDateTime" => $"; write '.{member.Name}' after it",
            _ => string.Empty,
        };

        scope.Invalid(
            written.Location,
            $"'{call.Written}' takes a {type} as its {(place == 0 ? "first" : "second")} argument, not a {value.TypeName}{advice}"
        );

        return null;
    }

    private static SqlExpr? InText(Expression written, GoodbType type) =>
        written.Unwrapped is not LiteralExpression { Kind: LiteralKind.Text } literal ? null
        : type.Name == "Date"
            ? DateLiteral.TryParse(literal.Text, out var date) ? new DateExpr(date)
                : null
        : TimeLiteral.TryParse(literal.Text, out var ticks) ? new TimeExpr(ticks)
        : null;

    private static string PathOf(Expression written) =>
        written.Unwrapped switch
        {
            NameExpression name => name.Path,
            ParameterExpression parameter => parameter.Name,
            _ => "…",
        };

    // A constant is already held to the names of IANA.
    private bool IsJudged(Operand zone) =>
        scope.ConstantText(zone) is not null || scope.TryJudgeZoneBeforeSend(zone);

    private Operand? Zone(Expression written)
    {
        if (expressions.Translate(written, GoodbType.String) is not { } zone)
        {
            return null;
        }

        if (zone.Type != GoodbType.String)
        {
            scope.Invalid(
                written.Location,
                $"the name of a time zone is a String, not a {zone.TypeName}"
            );

            return null;
        }

        // A text of the unit, written here or by the 'let' that is named here.
        if (scope.ConstantText(zone) is { } text && !TimeZoneNames.Contains(text))
        {
            scope.Report(DiagnosticDescriptors.UnknownTimeZone, written.Location, text);

            return null;
        }

        return zone;
    }
}
