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

        // A constant is already held to the names of IANA.
        var isJudged = scope.ConstantText(zone) is not null || scope.TryJudgeZoneBeforeSend(zone);

        return new Operand(
            new InZoneExpr(instant.Sql, zone.Sql, isJudged),
            GoodbType.From("LocalDateTime")
        )
        {
            Absence = instant.Absence | zone.Absence,
        };
    }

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
