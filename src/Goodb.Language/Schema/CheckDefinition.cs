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
        List<DiagnosticInfo> diagnostics,
        EntityModel? declaring = null
    )
    {
        if (constraint.Check is not { } expression)
        {
            return null;
        }

        var scope = new Scope(entity, members, convention, database, diagnostics, sessions: null)
        {
            IsNamedAsRule = constraint.IsNamedAsRule,
            Declaring = declaring,
            HeldBy = constraint.Database,
        };

        // A call of the module is refused by the scope, and one that a check takes (124) is translated.
        var refused = Calls(expression)
            .FirstOrDefault(x =>
                !x.IsOfTheDatabase && LanguageFunctions.Find(x.Name) is not { IsTakenInCheck: true }
            );

        return IsCalling(refused, scope, "a check: a row is checked only when it is written")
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
        string? alias = null,
        EntityModel? declaring = null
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
            Declaring = declaring,
        };

        return IsCalling(
            Calls(expression).FirstOrDefault(),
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
        List<DiagnosticInfo> diagnostics,
        EntityModel? declaring = null
    )
    {
        // A policy is a rule wherever it was written.
        var scope = new Scope(entity, members, convention, database, diagnostics, sessions)
        {
            IsNamedAsRule = true,
            Declaring = declaring,
        };

        return new PredicateTranslator(scope).Condition(policy.Condition);
    }

    private static IEnumerable<FunctionExpression> Calls(Expression expression) =>
        expression.DescendantsAndSelf().OfType<FunctionExpression>();

    // 'now()' is taken by the translator of every definition, and neither a check nor an index has a time of its
    // own.
    private static bool IsCalling(FunctionExpression? called, Scope scope, string where)
    {
        if (called is null)
        {
            return false;
        }

        scope.Invalid(called.Location, $"a function is not called in {where}");

        return true;
    }

    // Inside a check a name is a member of the entity, a to-one reference standing for its column, or a part of one
    // standing for the column of that part (096), and a literal is part of the definition.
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

        /// <summary>The entity, where what is refused is reported: it says what its relationships are.</summary>
        public EntityModel? Declaring { get; init; }

        /// <summary>The one database that holds a check, or null where every one of the project does.</summary>
        public DatabaseName? HeldBy { get; init; }

        private bool IsPolicy => sessions is not null;

        private string Expression =>
            IsOfAnIndex ? "the condition of an index" : "a check expression";

        public override bool WarnsOfCase => false;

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
            Alias is not null && value.Value.Module == Alias ? Name(value.AsPath())
            : value.Value.Module is null && HasMemberNamedSession ? RefuseMemberNamedSession(value)
            : sessions is null ? base.Session(value)
            : sessions(value);

        private bool HasMemberNamedSession =>
            members.Any(x => x.Name == SessionExpression.Library)
            || Declaring?.References.Any(x => x.Name == SessionExpression.Library) == true;

        // Members have no row before them here, so the name would be of both (105).
        private Operand? RefuseMemberNamedSession(SessionExpression value)
        {
            Invalid(value.Location, SessionMember.Problem(entity, value.Value.Name));

            return null;
        }

        protected override string Subject => entity;

        protected override TargetDatabase Database => database;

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
                if (PartOf(name) is { } part)
                {
                    return Read(part, name.Location);
                }

                Path(name);

                return null;
            }

            var segment = name.Segments[0];
            var member = MemberOf(segment);

            if (member is null)
            {
                Unknown(segment);

                return null;
            }

            return Read(member, segment.Location);
        }

        private Operand? Read(PropertyModel member, LocationInfo location)
        {
            if (EntityColumns.IsSeveralColumns(member))
            {
                Report(
                    DiagnosticDescriptors.SeveralColumnsForOneValue,
                    location,
                    $"'{member.Name}' of '{entity}' is held by several columns, and {Expression} takes one value"
                        + PartInstead(member)
                );

                return null;
            }

            return new Operand(
                MemberColumn.Of(member, convention),
                GoodbType.From(member.DslType),
                member
            )
            {
                Absence = Absence.If(member.IsNullable),
            };
        }

        // The part of a reference that a path of two names is; a policy reads none.
        private PropertyModel? PartOf(NameExpression path) =>
            IsPolicy || path.Segments.Count != 2
                ? null
                : members.FirstOrDefault(x =>
                    x.HeldPart is not null
                    && x.Name == PartName.Of(path.Segments[0].Text, path.Segments[1].Text)
                );

        // One of the reference itself says whether the reference is there.
        private string PartInstead(PropertyModel reference)
        {
            var own = IsPolicy
                ? null
                : members.FirstOrDefault(x =>
                    x.HeldPart is { IsShared: false }
                    && PartName.MemberOf(x.Name) == reference.Name
                    && !EntityColumns.IsSeveralColumns(x)
                );

            var row = Alias is null ? "" : $"{Alias}.";

            return own is null
                ? ""
                : $"; name one of its parts, as in '{row}{own.Name} is not null'";
        }

        // What is refused of a path is said for what its first name is (#246).
        private void Path(NameExpression path)
        {
            var first = path.Segments[0];
            var member = MemberOf(first);

            if (member is { StandsForReference: false })
            {
                Invalid(
                    path.Location,
                    RefusedValuePath.Of(member, path, JsonReadRefusal!, InsteadOfPart(member))
                );
            }
            else if (Declaring?.Collections.Any(x => x.Name == first.Text) == true)
            {
                Invalid(
                    path.Location,
                    $"'{first.Text}' is a collection, which {JsonReadRefusal} does not read"
                );
            }
            else if (member is null && Declaring?.References.Any(x => x.Name == first.Text) != true)
            {
                Unknown(first);
            }
            else
            {
                Invalid(
                    path.Location,
                    $"relationship navigation is not allowed in {Expression}" + KeyOf(member)
                );
            }
        }

        private void Unknown(NameSegment segment) =>
            Report(
                DiagnosticDescriptors.ConstraintUnknownMember,
                segment.Location,
                segment.Text,
                entity
            );

        // A policy has no SQL of its own to fall back to, so it is told to compare the value, where its type is compared.
        // The 'where' of a 'matched by', which names the row, picks no condition that is written in SQL: nothing is
        // advised there.
        private string InsteadOfPart(PropertyModel member) =>
            IsPolicy
                ? (
                    GoodbType.From(member.DslType).IsComparable
                        ? $"; compare '{member.Name}' itself"
                        : ""
                )
            : Alias is not null ? ""
            : IsOfAnIndex
                ? "; write the condition of 'where:' in SQL, with language: \"sql\" and a name:, which every database "
                    + "that holds the index has to run"
            : BoundOfLength(member) + CheckInSql(member);

        private string CheckInSql(PropertyModel member)
        {
            const string arguments = "(\"…\", language: \"sql\", name: \"…\")";
            var rules = $" write SQL over the columns in the rules of '{entity}', as ";
            var zone = member.DslType == "DateTime" ? ", naming the time zone in it" : "";

            if (HeldBy == DatabaseName.Sqlite || database.IsSqliteAlone())
            {
                return rules + "sqlite::check" + arguments;
            }

            var postgres = rules + "postgres::check" + arguments + zone;

            return HeldBy == DatabaseName.PostgreSql || IsForPostgreSqlAlone
                ? postgres
                : postgres
                    + ", and sqlite::check with the SQL of SQLite, which takes every row without it";
        }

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

        // One of the module at the statement of a migration: that of a schema is refused where it is read (124).
        public override Operand? DatabaseCall(
            FunctionExpression call,
            PredicateTranslator translator
        )
        {
            if (IsOfAnIndex || IsPolicy)
            {
                return base.DatabaseCall(call, translator);
            }

            Report(
                DiagnosticDescriptors.FunctionNotCalledHere,
                call.Location,
                call.Written,
                RuleNaming.Quoted(IsNamedAsRule, "check"),
                ReasonsOfNoCall.HidesOneOfCheck(call.Name)
            );

            return null;
        }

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
                IsOfAnIndex ? "where"
                    : IsPolicy ? "policy"
                    : "check",
                member?.Name ?? "a literal",
                type
            );

        // A reference of one column is the key that a path through it is most often written for.
        private static string KeyOf(PropertyModel? reference) =>
            reference is not null && !EntityColumns.IsSeveralColumns(reference)
                ? $"; '{reference.Name}' alone is the key that the reference holds"
                : "";

        private static string BoundOfLength(PropertyModel member) =>
            member.DslType is "String" or "Bytes"
                ? "; bound it with @min_length or @max_length, or else"
                : ";";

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
