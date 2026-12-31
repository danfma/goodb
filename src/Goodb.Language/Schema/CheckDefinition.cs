using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The condition of a <c>check</c> constraint: the same expression rules as <c>where</c> (016 FR-008).</summary>
internal static class CheckDefinition
{
    /// <summary>
    /// What a check of a validated schema holds a row to: its SQL, or its expression, and a constraint without a
    /// valid one throws.
    /// </summary>
    public static CheckCondition Of(
        ConstraintModel constraint,
        string entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention
    ) =>
        constraint.Sql is { } sql
            ? new SqlCondition(sql)
            : new ExpressionCondition(
                // Validation has judged it for the databases of the project (077), so it is read by the widest rules.
                Condition(constraint, entity, members, convention, TargetDatabase.PostgreSql, [])
                    ?? throw new System.InvalidOperationException(
                        $"A check of entity '{entity}' reached the emitters without a valid expression."
                    )
            );

    /// <summary>
    /// Returns the typed condition, or <see langword="null"/> after adding to <paramref name="diagnostics"/> why there
    /// is none.
    /// </summary>
    public static SqlExpr? Condition(
        ConstraintModel constraint,
        string entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        TargetDatabase database,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (constraint.Check is not { } expression)
        {
            return null;
        }

        var scope = new Scope(entity, members, convention, database, diagnostics, sessions: null)
        {
            IsNamedAsRule = constraint.IsNamedAsRule,
        };

        return IsCalling(expression, scope, "a check: a row is checked only when it is written")
            ? null
            : new PredicateTranslator(scope).Condition(expression);
    }

    /// <summary>
    /// The condition of the <c>where:</c> of an index (063): that of a check, without what a database takes in no
    /// index. Null after adding to <paramref name="diagnostics"/> why there is none.
    /// </summary>
    public static SqlExpr? ConditionOfIndex(
        IndexModel index,
        string entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        TargetDatabase database,
        List<DiagnosticInfo> diagnostics,
        string? alias = null
    )
    {
        if (index.Where is not { } expression)
        {
            return null;
        }

        var scope = new Scope(entity, members, convention, database, diagnostics, sessions: null)
        {
            IsOfAnIndex = true,
            IsNamedAsRule = index.IsNamedAsRule,
            Alias = alias,
        };

        return IsCalling(
            expression,
            scope,
            "an index: its rows would not stay the ones it was built of"
        )
            ? null
            : new PredicateTranslator(scope).Condition(expression);
    }

    /// <summary>The condition of a policy (041): that of a check, which may also read the values of the session.</summary>
    public static SqlExpr? ConditionOfPolicy(
        PolicyModel policy,
        string entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        System.Func<SessionExpression, Operand?> sessions,
        TargetDatabase database,
        List<DiagnosticInfo> diagnostics
    )
    {
        // A policy is a rule wherever it was written.
        var scope = new Scope(entity, members, convention, database, diagnostics, sessions)
        {
            IsNamedAsRule = true,
        };

        return new PredicateTranslator(scope).Condition(policy.Condition);
    }

    // std::now() is taken by the translator of every definition, and neither a check nor an index has a time of its
    // own.
    private static bool IsCalling(Expression expression, Scope scope, string where)
    {
        var called = expression.DescendantsAndSelf().OfType<FunctionExpression>().FirstOrDefault();

        if (called is null)
        {
            return false;
        }

        scope.Invalid(called.Location, $"a function is not called in {where}");

        return true;
    }

    // Inside a check a name is a member of the entity, or a to-one reference standing for its column, and a literal is
    // part of the definition.
    private sealed class Scope(
        string entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention,
        TargetDatabase database,
        List<DiagnosticInfo> diagnostics,
        System.Func<SessionExpression, Operand?>? sessions
    ) : PredicateScope(diagnostics)
    {
        public override bool IsDefinition => true;

        public override string? JsonReadRefusal =>
            IsPolicy ? "a policy"
            : IsOfAnIndex ? "an index"
            : "a check";

        public bool IsOfAnIndex { get; init; }

        public bool IsNamedAsRule { get; init; }

        /// <summary>What names the row in front of a member, where an <c>on conflict</c> says the condition.</summary>
        public string? Alias { get; init; }

        private bool IsPolicy => sessions is not null;

        private string Expression =>
            IsOfAnIndex ? "the condition of an index" : "a check expression";

        public override bool IsForPostgreSqlAlone => database.IsPostgreSqlAlone();

        public override GoodbType? JsonTypeOf(Expression receiver)
        {
            if (receiver.Unwrapped is not NameExpression name)
            {
                return null;
            }

            var memberName =
                Alias is not null
                    ? (
                        name.Segments.Count == 2 && name.Segments[0].Text == Alias
                            ? name.Segments[1].Text
                            : null
                    )
                : name.Segments.Count == 1 ? name.Segments[0].Text
                : null;

            if (memberName is null)
            {
                return null;
            }

            var property = members.FirstOrDefault(x => x.Name == memberName);

            return property is not null && GoodbType.From(property.DslType) is { IsJson: true } type
                ? type
                : null;
        }

        // Under a function SQLite loses how the column of a Decimal compares, and reads a Float as a Double (078).
        // A policy and a project of PostgreSQL alone (077) have no SQLite to agree with.
        public override bool TakesFallbackOf(GoodbType type) =>
            IsPolicy
            || IsForPostgreSqlAlone
            || !type.IsNumeric
            || ArithmeticTranslator.ComputesAlike(type);

        public override Operand? Session(SessionExpression value) =>
            sessions is null ? base.Session(value) : sessions(value);

        protected override string Subject => entity;

        public override Operand? Name(NameExpression written)
        {
            var name = written;

            if (Alias is not null)
            {
                if (written.Segments.Count < 2 || written.Segments[0].Text != Alias)
                {
                    Invalid(written.Location, $"a member is read as '{Alias}.member' here");

                    return null;
                }

                name = written with
                {
                    Segments = new EquatableArray<NameSegment>([.. written.Segments.Skip(1)]),
                };
            }

            if (name.Segments.Count > 1)
            {
                Invalid(
                    name.Location,
                    $"relationship navigation is not allowed in {Expression}" + InsteadOf(name)
                );

                return null;
            }

            var segment = name.Segments[0];
            var member = MemberOf(segment);

            if (member is null)
            {
                Report(
                    DiagnosticDescriptors.ConstraintUnknownMember,
                    segment.Location,
                    segment.Text,
                    entity
                );

                return null;
            }

            if (EntityColumns.IsSeveralColumns(member))
            {
                Report(
                    DiagnosticDescriptors.SeveralColumnsForOneValue,
                    segment.Location,
                    $"'{segment.Text}' of '{entity}' is held by several columns, and {Expression} takes one value"
                );

                return null;
            }

            var column = EntityColumns.ValueColumn(member, convention);
            var type = GoodbType.From(member.DslType);

            var read = new ColumnExpr(null, column, member.Stored);

            return new Operand(read, type, member) { Absence = Absence.If(member.IsNullable) };
        }

        // A reference of one column is the key that a path through it is most often written for.
        private string InsteadOf(NameExpression path) =>
            MemberOf(path.Segments[0]) is { StandsForReference: true } member
            && !EntityColumns.IsSeveralColumns(member)
                ? $"; '{member.Name}' alone is the key that the reference holds"
                : "";

        private PropertyModel? MemberOf(NameSegment segment) =>
            members.FirstOrDefault(x => x.Name == segment.Text);

        public override Operand? Parameter(ParameterExpression parameter)
        {
            Invalid(
                parameter.Location,
                IsOfAnIndex ? "an index takes no parameters" : "a check takes no parameters"
            );

            return null;
        }

        public override Operand? ListParameter(ParameterExpression parameter) =>
            Parameter(parameter);

        public override Operand Literal(LiteralExpression literal, GoodbType type) =>
            new(Definition(literal, type), type);

        public override void Refused(
            LiteralExpression literal,
            GoodbType? expected,
            PropertyModel? member
        )
        {
            var descriptor = expected?.Name switch
            {
                "DateTime" => DiagnosticDescriptors.NotAnInstant,
                "LocalDateTime" => DiagnosticDescriptors.NotALocalDateTime,
                "Decimal" => DiagnosticDescriptors.NotADecimal,
                _ => null,
            };

            // A number that the type of a numeric member cannot hold is refused for that, not for its kind.
            var isOutOfReach =
                literal.Kind == LiteralKind.Number
                && member is not null
                && GoodbType.From(member.DslType).IsNumeric;

            if (member is null || isOutOfReach && descriptor is null)
            {
                base.Refused(literal, expected, member);
                return;
            }

            if (descriptor is null)
            {
                var type = expected?.Name ?? member.DslType;

                Report(
                    DiagnosticDescriptors.LiteralOfAnotherType,
                    literal.Location,
                    literal.Text,
                    member.TypeName,
                    member.Name,
                    // A check has no word for true or false.
                    type == "Bool"
                        ? HowToTest(member.Name)
                        : ConstraintArguments.HowToWrite(type)
                );

                return;
            }

            Report(descriptor, literal.Location, literal.Text, member.Name);
        }

        // Only a check is written again as a whole: the condition of an index or of a policy is what has to change.
        private string HowToTest(string member) =>
            IsOfAnIndex || IsPolicy
                ? $"write {member} or !{member}"
                : $"write {RuleNaming.PrefixOf(IsNamedAsRule)}check({member}) or "
                    + $"{RuleNaming.PrefixOf(IsNamedAsRule)}check(!{member})";

        public override void Invalid(LocationInfo location, string message)
        {
            if (sessions is null)
            {
                Report(
                    IsOfAnIndex ? DiagnosticDescriptors.InvalidIndexCondition
                        : IsForPostgreSqlAlone ? DiagnosticDescriptors.UnrunnableCheckOnPostgreSql
                        : DiagnosticDescriptors.UnrunnableCheck,
                    location,
                    entity,
                    message
                );

                return;
            }

            Report(
                DiagnosticDescriptors.InvalidPolicy,
                location,
                $"a policy of '{entity}' cannot be written: {message}"
            );
        }

        public override void Incomparable(
            Operand left,
            Operand right,
            LocationInfo location,
            string problem
        )
        {
            if (left.Member is null || right.Member is null)
            {
                base.Incomparable(left, right, location, problem);
                return;
            }

            Report(
                DiagnosticDescriptors.ComparedMembersOfOtherTypes,
                location,
                entity,
                left.TypeName,
                left.Member.Name,
                right.TypeName,
                right.Member.Name
            );
        }

        public override void Unsupported(
            PropertyModel? member,
            GoodbType type,
            ComparisonOperator comparison,
            LocationInfo location
        ) =>
            Report(
                DiagnosticDescriptors.ConstraintTypeMismatch,
                location,
                IsOfAnIndex ? "where" : "check",
                member?.Name ?? "a literal",
                type
            );

        // The translator has refused a date and time that is not of its type.
        private static SqlExpr Definition(LiteralExpression literal, GoodbType type)
        {
            if (type.Name == "DateTime" && InstantLiteral.TryParse(literal.Text, out var ticks))
            {
                return new InstantExpr(ticks);
            }

            if (
                type.Name == "LocalDateTime"
                && LocalDateTimeLiteral.TryParse(literal.Text, out var clock)
            )
            {
                return new WallClockExpr(clock);
            }

            if (type.Name == "Date" && DateLiteral.TryParse(literal.Text, out var date))
            {
                return new DateExpr(date);
            }

            if (type.Name == "Time" && TimeLiteral.TryParse(literal.Text, out var time))
            {
                return new TimeExpr(time);
            }

            // SQLite stores a key in upper case; PostgreSQL reads any case.
            if (type.Name == "Uuid" && UuidLiteral.TryParse(literal.Text, out var id))
            {
                return new LiteralExpr(literal.Kind, id.ToString("D").ToUpperInvariant());
            }

            // A Decimal that loses digits as a number is quoted, its sign included.
            var isLongDecimal =
                type == GoodbType.Decimal && DecimalLiteral.Sql(literal.Text) != literal.Text;

            return new LiteralExpr(isLongDecimal ? LiteralKind.Text : literal.Kind, literal.Text);
        }
    }
}
