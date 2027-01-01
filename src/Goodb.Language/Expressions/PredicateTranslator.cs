using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// Types an expression and turns it into SQL (016 FR-007). What the names mean comes from the
/// <see cref="PredicateScope"/>, so <c>where</c> and <c>check</c> follow one set of rules (FR-008).
/// </summary>
internal sealed class PredicateTranslator(PredicateScope scope)
{
    private const string KeyComparisonExpectation =
        "a key is compared with a key of the same type, by '==' or '!='";

    private ArithmeticTranslator Numbers => new(scope, this);

    private TextTranslator Texts => new(scope, this);

    private MomentTranslator Moments => new(scope, this);

    private JsonValueTranslator JsonValues => new(scope, this);

    /// <summary>Returns the SQL condition, or <see langword="null"/> after reporting why there is none.</summary>
    public SqlExpr? Condition(Expression expression) =>
        Truth(expression) is { } truth ? Alone(expression, truth).Sql : null;

    private Operand? Truth(Expression expression)
    {
        var operand = Translate(expression, GoodbType.Bool);

        if (operand is null)
        {
            return null;
        }

        if (operand.Type != GoodbType.Bool)
        {
            scope.Invalid(
                expression.Location,
                $"this is a value of type {operand.TypeName}, not a condition; compare it with something"
            );

            return null;
        }

        return scope.RefusesMissing(operand, expression.Location) ? null : operand;
    }

    /// <summary>
    /// A value that is compared or searched for alone, or null after reporting why there is none: one that may be missing
    /// is not (052). A comparison refuses where it is built, after each side has typed the other.
    /// </summary>
    internal Operand? Sought(
        Expression expression,
        GoodbType? expected,
        PropertyModel? against = null
    ) =>
        Translate(expression, expected, against) is { } operand
        && !scope.RefusesMissing(operand, expression.Location)
            ? operand
            : null;

    // What a chain goes through is apart from the other cases, whose room in the frame a long one would take at each of
    // its links until the method is optimised.
    internal Operand? Translate(
        Expression expression,
        GoodbType? expected,
        PropertyModel? against = null
    ) =>
        expression switch
        {
            LogicalExpression x => Logical(x),
            ArithmeticExpression x => Numbers.Arithmetic(x, expected),
            BitExpression x => Numbers.Bits(x),
            CallExpression x => Call(x),
            _ => TranslateAnyOther(expression, expected, against),
        };

    private Operand? TranslateAnyOther(
        Expression expression,
        GoodbType? expected,
        PropertyModel? against
    ) =>
        expression switch
        {
            NotExpression x => Not(x),
            GroupedExpression x => Grouped(x, expected, against),
            ComparisonExpression x => Comparison(x),
            NullTestExpression x => NullTest(x),
            NegationExpression x => Numbers.Negation(x, expected),
            PrefixExpression x => Numbers.Prefix(x, expected),
            AggregateCallExpression x => Aggregate(x),
            SubqueryExpression x => scope.Subquery(x),
            ItemExpression x => Item(x),
            JsonValueExpression x => JsonValues.Read(x),
            PropertyExpression x => Property(x),
            LikeExpression x => Texts.Like(x),
            InZoneExpression x => Moments.InZone(x),
            ChoiceExpression x => Choice(x, expected, isAssigned: false),
            CoalesceExpression x => Coalesce(x, expected),
            MembershipExpression x => Membership(x),
            NameExpression x => scope.IsKey(x) ? OneValue(x, x.Path) : Name(x),
            ParameterExpression x => scope.IsKey(x) ? OneValue(x, x.Name) : scope.Parameter(x),
            FunctionExpression x => Function(x),
            SessionExpression x => scope.Session(x),
            LiteralExpression x => Literal(x, expected, against),
            NullExpression x => Misplaced(x),
            _ => throw new System.NotSupportedException(
                $"Unknown expression: {expression.GetType().Name}"
            ),
        };

    private Operand? Call(CallExpression call)
    {
        if (call.OldForm?.OfCollection is { } old && IsCollectionOfValues(call.Receiver))
        {
            scope.Report(old.Problem());
        }

        return Called(call);
    }

    private bool IsCollectionOfValues(Expression receiver) =>
        scope.TableCollectionOf(receiver) is not null
        || scope.IsReadValues(receiver)
        || scope.IsValueCollection(receiver);

    private Operand? Called(CallExpression call) =>
        call switch
        {
            _ when IsNeedless(call.Receiver, call.IsConditional) => Needless(
                (ItemExpression)call.Receiver,
                call.Method,
                call.Location
            ),
            _ when scope.TableCollectionOf(call.Receiver) is { } collection
                    && call.Method is "Contains" or "ContainsKey" => InTable(call, collection),
            { Method: "Contains" or "ContainsKey" } when scope.IsReadValues(call.Receiver) =>
                scope.SearchValues(call),
            _ when scope.IsValueCollection(call.Receiver) => new ValueCollectionSearch(
                scope,
                this
            ).Call(call),
            { IsMembership: true } => NotSearched(call),
            _ => Texts.Call(call),
        };

    // One that a named query selects (098), read where no query beside it gives it a type.
    private Operand? Misplaced(NullExpression missing)
    {
        scope.Report(
            DiagnosticDescriptors.SyntaxError,
            missing.Location,
            NullExpression.Misplaced
                + ", or as a member of one of several queries joined with 'also'"
        );

        return null;
    }

    // A value of a column is read with its key; rows of their own are for the scope to find.
    private Operand? Item(ItemExpression item) =>
        JsonValues.TryRefuseUncastItem(item) ? null
        : scope.IsValueCollection(item.Receiver) ? new ValueCollectionSearch(scope, this).Item(item)
        : scope.Item(item, []);

    // A member of an item that is an entity is a member of a row; anything else is a property of a value.
    private Operand? Property(PropertyExpression property)
    {
        if (ItemOf(property) is var (item, path))
        {
            return scope.Item(item, path);
        }

        return IsNeedless(property.Receiver, property.IsConditional)
            ? Needless((ItemExpression)property.Receiver, property.Name, property.Location)
            : Member(
                () => Translate(property.Receiver, expected: null),
                property.Name,
                property.Location,
                property.OldForm
            );
    }

    // One that an extension computes (106), or else one that the value has by itself.
    private Operand? Member(
        System.Func<Operand?> read,
        string member,
        LocationInfo location,
        OldForm? oldForm
    )
    {
        Operand? OfTheLanguage(Operand receiver) => MemberOf(receiver, member, location, oldForm);

        if (scope.Site is { } site && site.Functions.Written.Members.HasOneNamed(member))
        {
            return new FunctionCallTranslator(scope, this, site).Member(
                read,
                member,
                location,
                OfTheLanguage
            );
        }

        return read() is { } value ? OfTheLanguage(value) : null;
    }

    private Operand? MemberOf(
        Operand receiver,
        string member,
        LocationInfo location,
        OldForm? oldForm
    ) =>
        MethodCatalog.MomentMember(member) is { } moment
            ? Moments.Member(receiver, moment, location)
            : Texts.Property(receiver, member, location, oldForm);

    // The item of entities that a path of members starts at, with the path, or null.
    private (ItemExpression Item, IReadOnlyList<NameSegment> Path)? ItemOf(
        PropertyExpression property
    )
    {
        var path = new List<NameSegment>();
        Expression receiver = property;

        while (receiver is PropertyExpression x)
        {
            path.Insert(0, new NameSegment(x.Name, x.Location, x.IsConditional));
            receiver = x.Receiver;
        }

        return receiver is ItemExpression item && scope.IsEntityItem(item) ? (item, path) : null;
    }

    // '?.' after a value, which is followed by a property or a method and no member.
    private bool IsNeedless(Expression receiver, bool isConditional) =>
        isConditional && receiver is ItemExpression item && !scope.IsEntityItem(item);

    private Operand? Needless(ItemExpression item, string member, LocationInfo location)
    {
        var map = item.Receiver is NameExpression name
            ? name.Segments[name.Segments.Count - 1].Text
            : "map";

        scope.Report(
            DiagnosticDescriptors.NeedlessConditionalAccess,
            location,
            map + "[…]",
            member
        );

        return null;
    }

    // A collection with a table is searched in its rows (048).
    private Operand? InTable(CallExpression call, ReferenceModel collection)
    {
        var search = new ValueCollectionSearch(scope, this);
        var isMap = collection.Kind == ReferenceKind.Map;

        if (isMap != (call.Method == "ContainsKey"))
        {
            scope.Invalid(
                call.Location,
                isMap
                    ? "a Map is searched by its keys, with 'has_key(…)'"
                    : $"'has_key' asks a Map, not a {collection.Kind}"
            );

            return null;
        }

        return scope.Holds(call, isMap ? CollectionTables.Key : CollectionTables.Value, search);
    }

    private Operand? OneValue(Expression expression, string written)
    {
        // The parts of a key are members of a row; a parameter has no members.
        var advice =
            expression is ParameterExpression
                ? "compare it as a whole, or take the part as a parameter of its own"
            : scope.ExampleKeyPart(expression) is { } part
                ? $"name one of its parts, such as '{part}'"
            : "name one of its parts";

        scope.Report(
            DiagnosticDescriptors.SeveralColumnsForOneValue,
            expression.Location,
            $"'{written}' is an entity key, and one value is expected here; {advice}"
        );

        return null;
    }

    /// <summary>A value that may be an entity key, as 'order by', 'let', and key projections take one.</summary>
    public Operand? ReadWhole(Expression expression) =>
        scope.IsKey(expression.Unwrapped) ? Whole(expression.Unwrapped) : Read(expression);

    /// <summary>
    /// Reads a complete entity key expression, reporting <c>ORM342</c> and returning <see langword="null"/> when the
    /// key holds only a partial prefix of its columns (086, 087).
    /// </summary>
    public Operand? ReadCompleteKey(Expression expression)
    {
        if (ReadWhole(expression) is not { Key: { } key } operand)
        {
            return null;
        }

        if (key.IsPartial)
        {
            return OneValue(
                expression.Unwrapped,
                WrittenOperand(expression.Unwrapped) ?? "the key"
            );
        }

        return operand;
    }

    private Operand? Whole(Expression expression) =>
        expression is ParameterExpression parameter
            ? scope.Parameter(parameter)
            : scope.Name((NameExpression)expression);

    // Two keys of one type are equal when every column is (040, 086).
    private Operand? Keys(ComparisonExpression comparison)
    {
        var left = ReadWhole(comparison.Left);
        var right = ReadWhole(comparison.Right);

        if (
            left is null
            || right is null
            || scope.RefusesMissing(left, comparison.Location)
            || scope.RefusesMissing(right, comparison.Location)
        )
        {
            return null;
        }

        var isEquality = comparison.Operator == ComparisonOperator.Equal;

        if (!isEquality && comparison.Operator != ComparisonOperator.NotEqual)
        {
            scope.Report(
                DiagnosticDescriptors.SeveralColumnsForOneValue,
                comparison.Location,
                KeyComparisonExpectation
            );

            return null;
        }

        if (left.Key is { IsPartial: true })
        {
            return OneValue(
                comparison.Left.Unwrapped,
                WrittenOperand(comparison.Left.Unwrapped) ?? "the key"
            );
        }

        if (right.Key is { IsPartial: true })
        {
            return OneValue(
                comparison.Right.Unwrapped,
                WrittenOperand(comparison.Right.Unwrapped) ?? "the key"
            );
        }

        if ((left.Key is null) != (right.Key is null))
        {
            scope.Report(
                DiagnosticDescriptors.ReferenceComparedWithPlainValue,
                comparison.Location,
                PlainValueComparisonProblem(comparison, left, right, scope.HasParameters)
            );

            return null;
        }

        var first = left.Key!;
        var second = right.Key!;

        if (first.Identity != second.Identity)
        {
            scope.Report(
                DiagnosticDescriptors.IncompatibleKeyTypes,
                comparison.Location,
                $"Cannot compare key of type '{first.KeyType.Name}' with key of type '{second.KeyType.Name}'"
            );

            return null;
        }

        var columns = first.Held.Select(x =>
            (first.Part(x)!.Sql, second.Part(x)!.Sql, first.Part(x)!.Type)
        );
        var sql = isEquality ? KeyMatch.Equal(columns) : KeyMatch.NotEqual(columns);

        return new Operand(sql, GoodbType.Bool) { Absence = left.Absence | right.Absence };
    }

    private Operand? Aggregate(AggregateCallExpression call)
    {
        if (scope.IsValueCollection(call.Argument))
        {
            return AggregateFunctions.ShapeOf(call.Kind).AcceptsColumnValues
                ? new ValueCollectionSearch(scope, this).Count(call)
                : RefuseValueCollectionAggregate(call);
        }

        return scope.Aggregate(call);
    }

    private Operand? RefuseValueCollectionAggregate(AggregateCallExpression call)
    {
        scope.Report(
            DiagnosticDescriptors.AggregateOnValueCollection,
            call.Location,
            $"'{call.Name}' is not supported on a collection of values stored in a column; only 'count(…)' is"
        );

        return null;
    }

    // 'x in member', where the member is no collection of values.
    private Operand? NotSearched(CallExpression membership)
    {
        var receiver = membership.Receiver;

        var held =
            scope.IsCollection(receiver) ? "a collection of entities"
            : Translate(receiver, expected: null) is { } member ? $"a {member.TypeName}"
            : null;

        if (held is not null)
        {
            scope.Invalid(
                receiver.Location,
                $"'in' takes a list, or a member that is a collection of values, not {held}"
            );
        }

        return null;
    }

    // A number literal takes 'hint' when it is a value of it, and otherwise its own type (025 FR-004).
    internal Operand? Hinted(Expression expression, GoodbType? hint)
    {
        var numberHint = hint is { IsNumeric: true } ? hint : null;

        return expression switch
        {
            LiteralExpression { Kind: LiteralKind.Number } x => Number(x, numberHint),
            GroupedExpression x => Hinted(x.Inner, hint) is { } inner
                ? inner with
                {
                    Sql = new GroupExpr(inner.Sql),
                }
                : null,
            _ => Translate(expression, hint),
        };
    }

    private Operand Number(LiteralExpression literal, GoodbType? hint) =>
        Written(
            literal,
            hint is { } wanted && LiteralTypes.Fits(literal.Text, wanted)
                ? wanted
                : LiteralTypes.NaturalType(literal.Text)
        );

    /// <summary>
    /// A value computed for a place of type <paramref name="expected"/>, which gives its number literals their type.
    /// </summary>
    public Operand? Value(Expression expression, GoodbType expected) =>
        Hinted(expression, expected) is { } value ? Alone(expression, value) : null;

    /// <summary>
    /// The value that is assigned to a member, which types each branch of a <c>? :</c> that has a <c>null</c> (052).
    /// </summary>
    public Operand? Assigned(Expression expression, GoodbType expected) =>
        expression switch
        {
            GroupedExpression { YieldsNull: true } x => Assigned(x.Inner, expected) is { } inner
                ? inner with
                {
                    Sql = new GroupExpr(inner.Sql),
                }
                : null,
            ChoiceExpression { YieldsNull: true } x => Choice(x, expected, isAssigned: true),
            _ => Value(expression, expected),
        };

    /// <summary>The SQL of a value that the statement stores or returns.</summary>
    public static SqlExpr Output(Operand operand) =>
        operand.Type == GoodbType.Decimal
        && IsComputed(operand.Sql)
        && !AlreadyFitsDecimal(operand.Sql)
            ? new FitExpr(operand.Sql)
            : operand.Sql;

    /// <inheritdoc cref="ArithmeticTranslator.Compound"/>
    public Operand? Compound(
        NameExpression member,
        ArithmeticOperator operation,
        Expression value,
        LocationInfo location
    ) => Numbers.Compound(member, operation, value, location);

    // Each database compares a whole number with a wider number in its own way, so the renderers are told which it is.
    private static SqlExpr Compared(Operand operand, Operand other, GoodbType compared) =>
        operand.Type.NeedsConversionToCompareAs(compared)
            ? Converted(
                operand.Sql,
                operand.Type,
                compared,
                IsComputed(operand.Sql) || IsComputed(other.Sql)
            )
            : operand.Sql;

    // The author's parentheses stay around the conversion, so that what is converted is what a renderer looks for: a
    // column, which a check names and an index is on.
    private static SqlExpr Converted(SqlExpr sql, GoodbType from, GoodbType to, bool isComputed) =>
        sql is GroupExpr group
            ? new GroupExpr(Converted(group.Inner, from, to, isComputed))
            : new ComparedWholeExpr(sql, from, to, isComputed);

    // A whole number, or a text that is a Decimal, has no more digits than one holds.
    private static bool AlreadyFitsDecimal(SqlExpr sql) =>
        sql switch
        {
            GroupExpr group => AlreadyFitsDecimal(group.Inner),
            CastExpr { From.IsInteger: true } or TextCastExpr => true,
            AggregateExpr { Function: AggregateFunction.Sum, ValueType.IsInteger: true } => true,
            ScalarExpr { Block.Items: [ExpressionItem { Expr: AggregateExpr aggregate }] } =>
                AlreadyFitsDecimal(aggregate),
            _ => false,
        };

    private static bool IsComputed(SqlExpr sql) =>
        sql switch
        {
            GroupExpr group => IsComputed(group.Inner),
            ColumnExpr
            or HeldValueExpr
            or ParamExpr
            or WrittenValueExpr
            or RowValueExpr
            or JsonValueExpr
            or FitExpr => false,
            _ => true,
        };

    /// <summary>The value a result or a key is made of, with its own type.</summary>
    public Operand? Read(Expression expression) =>
        Translate(expression, expected: null) is { } value ? Alone(expression, value) : null;

    // The body of a function (103) or of a computed member (106) is kept whole beside an operator, and here nothing is
    // beside it.
    private static Operand Alone(Expression expression, Operand value) =>
        (
            expression is FunctionExpression
            || expression is NameExpression or PropertyExpression && value.IsBody
        ) && value.Sql is GroupExpr group
            ? value with
            {
                Sql = group.Inner,
            }
            : value;

    // 'alias.member.Length' is written like a path, so it is one until no member is found under that name.
    private Operand? Name(NameExpression name)
    {
        if (!scope.EndsInValueMember(name))
        {
            return scope.Name(name);
        }

        var receiver = name with
        {
            Segments = new EquatableArray<NameSegment>([
                .. name.Segments.Take(name.Segments.Count - 1),
            ]),
        };

        var member = name.Segments[name.Segments.Count - 1];

        return Member(() => Name(receiver), member.Text, member.Location, name.OldForm);
    }

    private Operand? Function(FunctionExpression call)
    {
        if (call.Library != LanguageFunctions.Library)
        {
            return scope.DatabaseCall(call, this);
        }

        if (call.IsNamedAlone && scope.DeclaresFunction(call.Name))
        {
            return scope.DatabaseCall(call with { Library = null, IsNamedAlone = false }, this);
        }

        if (LanguageFunctions.Find(call.Name) is not { } function)
        {
            scope.Invalid(call.Location, LanguageFunctions.Unknown(call.Name));

            return null;
        }

        if (!TakesAsMany(call, function))
        {
            return null;
        }

        return function switch
        {
            { Text: { } text } => Texts.Function(call, text),
            _ when function == LanguageFunctions.HasKey => HasKey(call),
            _ when function == LanguageFunctions.Now => new Operand(new NowExpr(), function.Result)
            {
                Input = call.Written + "()",
            },
            _ when function == LanguageFunctions.InstantOfPlace => Moments.InstantOfPlace(call),
            { Duration: not null } => Numbers.DurationAlone(call),
            _ => throw new System.InvalidOperationException(
                $"'{function.Name}' is a function of the language that is not translated."
            ),
        };
    }

    /// <summary>Whether a call gives as many arguments as the function takes, or else reports that it does not.</summary>
    internal bool TakesAsMany(FunctionExpression call, LanguageFunction function)
    {
        var count = function.Parameters.Count;

        if (call.Arguments.Count == count)
        {
            return true;
        }

        var taken = count switch
        {
            0 => "no argument",
            1 => "one argument",
            2 => "two arguments",
            _ => "three arguments",
        };

        scope.Invalid(
            call.Location,
            $"'{call.Written}' takes {taken}, as in '{function.Signature}'"
        );

        return false;
    }

    // Whether a Map has a key: one of a column, one that an entity holds, or one with a table.
    private Operand? HasKey(FunctionExpression call)
    {
        var map = call.Arguments[0];

        if (!IsCollectionOfValues(map))
        {
            if (Translate(map, expected: null) is { } value)
            {
                scope.Invalid(map.Location, $"'{call.Written}' asks a Map, not a {value.TypeName}");
            }

            return null;
        }

        return Call(
            new CallExpression(
                map,
                MethodCatalog.ContainsKey,
                new EquatableArray<Expression>([call.Arguments[1]]),
                call.Location
            )
        );
    }

    private Operand? Choice(ChoiceExpression choice, GoodbType? expected, bool isAssigned)
    {
        var condition = Condition(choice.Condition);

        using var part = scope.Skippable();
        var (then, otherwise) = Branches(choice, expected, isAssigned);

        if (condition is null || then is null || otherwise is null)
        {
            return null;
        }

        if (Common(then, otherwise, choice.Location) is not { } type)
        {
            return null;
        }

        var sql = new CaseExpr(
            condition,
            ArithmeticTranslator.Widened(then, type),
            ArithmeticTranslator.Widened(otherwise, type)
        );

        return new Operand(sql, type)
        {
            Absence = then.Absence | otherwise.Absence,
            Converted = Operand.CSharpOfEither(then, otherwise, type),
            Scalar = Operand.ScalarOfEither(then, otherwise, type),
            IsLiteral = then.IsLiteral && otherwise.IsLiteral,
        };
    }

    // The two values of a '?:'. A 'null' is of the type of the other value (113); where the choice is the value assigned,
    // the member types both (052).
    private (Operand? Then, Operand? Otherwise) Branches(
        ChoiceExpression choice,
        GoodbType? expected,
        bool isAssigned
    )
    {
        var isThenNull = choice.Then.Unwrapped is NullExpression;
        var isOtherwiseNull = choice.Otherwise.Unwrapped is NullExpression;

        if (isThenNull && isOtherwiseNull)
        {
            scope.Invalid(
                choice.Location,
                "both values of this '? :' are 'null', which leaves nothing to choose; "
                    + (
                        isAssigned
                            ? "assign 'null' itself"
                            : "write a value in one of them, which gives the other its type"
                    )
            );

            return default;
        }

        if (isThenNull)
        {
            var present = Branch(choice.Otherwise, expected, isAssigned, choice);

            return (MissingAs(present), present);
        }

        if (isOtherwiseNull)
        {
            var present = Branch(choice.Then, expected, isAssigned, choice);

            return (present, MissingAs(present));
        }

        return isAssigned
            ? (
                Branch(choice.Then, expected, true, choice),
                Branch(choice.Otherwise, expected, true, choice)
            )
            : Pair(choice.Then, choice.Otherwise, expected, choice);
    }

    private Operand? Branch(
        Expression value,
        GoodbType? expected,
        bool isAssigned,
        ChoiceExpression choice
    )
    {
        using var shown = scope.Showing(value, choice);

        return isAssigned ? Assigned(value, expected!.Value) : Typed(value, expected);
    }

    // NULL as a value of the type of the other branch, from which it also takes its type of C#.
    private static Operand? MissingAs(Operand? present) =>
        present is null
            ? null
            : present with
            {
                Sql = new NullExpr(),
                Absence = present.Absence | Absence.Written,
            };

    private Operand? Coalesce(CoalesceExpression coalesce, GoodbType? expected) =>
        ComparedFallback.Of(coalesce) is { } compared
            ? scope.ReadOr(
                () => CoalesceAsWritten(coalesce, expected),
                () => IsMeantBy(compared),
                compared.Location,
                $"'{compared.Operator}' is read before '??': write '{compared.Text}'"
            )
            : CoalesceAsWritten(coalesce, expected);

    private Operand? CoalesceAsWritten(CoalesceExpression coalesce, GoodbType? expected)
    {
        var (value, fallback) = Pair(
            coalesce.Left,
            coalesce.Right,
            expected,
            coalesce,
            skippable: coalesce.Right
        );

        if (value is null || fallback is null)
        {
            return null;
        }

        if (
            !value.CanBeNull
            && !value.Absence.IsShownNotToBe
            && value.Type != GoodbType.String
            && !scope.IsOfAnIndexKey
        )
        {
            var written = coalesce.IsAssignment ? "??=" : "??";

            scope.Invalid(
                coalesce.Location,
                $"'{written}' takes a value that can be null on its left, and this {value.TypeName} cannot"
            );

            return null;
        }

        if (Common(value, fallback, coalesce.Location) is not { } type)
        {
            return null;
        }

        var refused =
            !scope.TakesFallbackOf(value.Type) ? value.Type
            : !scope.TakesFallbackOf(fallback.Type) ? fallback.Type
            : !scope.TakesFallbackOf(type) ? type
            : (GoodbType?)null;

        if (refused is { } unsupported)
        {
            scope.Invalid(
                coalesce.Location,
                $"'??' over a {unsupported.Name} is not computed in the same way by both databases"
            );

            return null;
        }

        var sql = new CoalesceExpr(
            ArithmeticTranslator.Widened(value, type),
            ArithmeticTranslator.Widened(fallback, type),
            type
        );

        return new Operand(sql, type)
        {
            Absence =
                value.CanBeNull ? fallback.Absence
                : value.Absence.IsShownNotToBe ? Absence.Shown
                : Absence.None,
            Converted = Operand.CSharpOfEither(value, fallback, type),
            Scalar = Operand.ScalarOfEither(value, fallback, type),
            IsLiteral = value.IsLiteral && fallback.IsLiteral,
        };
    }

    // Whether the parentheses make one type of what has none without them (#434).
    private bool IsMeantBy(ComparedFallback compared) =>
        Read(compared.Value) is { } value
        && (value.CanBeNull || value.Type == GoodbType.String)
        && scope.TakesFallbackOf(value.Type)
        && Typed(compared.Fallback, value.Type) is { } fallback
        && IsOfOneType(value, fallback)
        && Typed(compared.Other, value.Type) is { } other
        && IsOfOneType(value, other);

    private static bool IsOfOneType(Operand first, Operand second) =>
        first.Type.ConvertsTo(second.Type) || second.Type.ConvertsTo(first.Type);

    // Two values of 'whole' that have to be of one type: a literal takes it from the other one.
    private (Operand? First, Operand? Second) Pair(
        Expression first,
        Expression second,
        GoodbType? expected,
        Expression whole,
        Expression? skippable = null
    )
    {
        if (IsLiteral(first) && !IsLiteral(second))
        {
            var (typed, literal) = Pair(second, first, expected, whole, skippable);

            return (literal, typed);
        }

        var one = OfAPair(first, expected, whole, skippable);

        var other = OfAPair(
            second,
            one is not null && !IsLiteral(first) ? one.Type : expected,
            whole,
            skippable
        );

        return (one, other);
    }

    private Operand? OfAPair(
        Expression expression,
        GoodbType? hint,
        Expression whole,
        Expression? skippable
    )
    {
        using var shown = scope.Showing(expression, whole);
        using var part = scope.Skippable(ReferenceEquals(expression, skippable));

        return Typed(expression, hint);
    }

    // A number literal keeps its own type where the hint cannot hold it, and so does any other literal.
    private Operand? Typed(Expression expression, GoodbType? hint) =>
        expression.Unwrapped is LiteralExpression { Kind: not LiteralKind.Number }
            ? Translate(expression, hint)
            : Hinted(expression, hint);

    private GoodbType? Common(Operand first, Operand second, LocationInfo location)
    {
        if (first.Type.MixesInstantWith(second.Type))
        {
            scope.Mixed(first, second, location);
            return null;
        }

        if (first.Type.ConvertsTo(second.Type))
        {
            return second.Type;
        }

        if (second.Type.ConvertsTo(first.Type))
        {
            return first.Type;
        }

        scope.Invalid(
            location,
            $"the two values are a {first.TypeName} and a {second.TypeName}, which C# does not take as one type without a cast"
        );

        return null;
    }

    private Operand? Logical(LogicalExpression logical)
    {
        var left = Truth(logical.Left);

        using var part = scope.Skippable();
        using var shown = scope.Showing(logical.Right, logical);
        var right = Truth(logical.Right);

        if (left is null || right is null)
        {
            return null;
        }

        var sql = new LogicalExpr(logical.Operator, left.Sql, right.Sql);

        return new Operand(sql, GoodbType.Bool) { Absence = left.Absence | right.Absence };
    }

    private Operand? Not(NotExpression not)
    {
        var operand = Truth(not.Operand);

        return operand is null
            ? null
            : operand with
            {
                Sql = new NotExpr(operand.Sql),
                Member = null,
                Scalar = null,
                Converted = null,
                Input = null,
            };
    }

    private Operand? Grouped(GroupedExpression group, GoodbType? expected, PropertyModel? against)
    {
        var inner = Translate(group.Inner, expected, against);

        return inner is null ? null : inner with { Sql = new GroupExpr(inner.Sql) };
    }

    /// <summary>Whether <c>is null</c> may stand after the expression, as far as its form says it.</summary>
    public bool TakesNullTest(Expression operand) =>
        scope.IsOfAnIndexKey
        || operand is NameExpression or ItemExpression or JsonValueExpression
        || operand is PropertyExpression property
            && (ItemOf(property) is not null || MayBeComputed(property.Name))
        || operand is FunctionExpression { IsOfTheDatabase: true }
        || IsLengthOfMember(operand)
        || operand is AggregateCallExpression;

    private Operand? NullTest(NullTestExpression test)
    {
        var missing =
            test.Operand is ParameterExpression parameter && scope.MayBeMissing(parameter)
                ? parameter
                : null;

        if (missing is null && !TakesNullTest(test.Operand))
        {
            scope.Invalid(test.Operand.Location, "only a member can be tested for 'null'");
            return null;
        }

        var operand = test.Operand switch
        {
            NameExpression name => scope.RowPresence(name)
                ?? (scope.IsKey(name) ? Whole(name) : Name(name)),
            // An item of entities is there or not, as a row is.
            ItemExpression item when scope.IsEntityItem(item) => scope.ItemPresence(item),
            var other => missing is null
                ? Translate(other, expected: null)
                : scope.Presence(missing),
        };

        if (operand is null)
        {
            return null;
        }

        // Some type has a computed member of the name, and this value does not.
        if (
            test.Operand is PropertyExpression read
            && ItemOf(read) is null
            && !operand.IsBody
            && !scope.IsOfAnIndexKey
        )
        {
            scope.Invalid(read.Location, "only a member can be tested for 'null'");

            return null;
        }

        if (operand.Key is { PresenceGuards.Count: > 0 } key)
        {
            var combinator = test.Negated ? LogicalOperator.And : LogicalOperator.Or;

            var combined = key
                .PresenceGuards.Skip(1)
                .Aggregate<SqlExpr, SqlExpr>(
                    new IsNullExpr(key.PresenceGuards[0], test.Negated),
                    (acc, guard) =>
                        new LogicalExpr(combinator, acc, new IsNullExpr(guard, test.Negated))
                );

            return new Operand(
                key.PresenceGuards.Count > 1 ? new GroupExpr(combined) : combined,
                GoodbType.Bool
            );
        }

        return new Operand(new IsNullExpr(operand.Sql, test.Negated), GoodbType.Bool);
    }

    private bool MayBeComputed(string member) =>
        scope.Site?.Functions.Written.Members.HasOneNamed(member) == true;

    // The length of a member, also of one of an item, which is missing where the member is.
    private bool IsLengthOfMember(Expression value) =>
        value is FunctionExpression { IsOfTheDatabase: false, Arguments: [var measured] } call
        && call.Name == LanguageFunctions.Length.Name
        && (
            measured is NameExpression
            || (measured is PropertyExpression member && ItemOf(member) is not null)
        );

    private Operand? Membership(MembershipExpression membership)
    {
        // 'x in t', where 't' names a collection of values with 'let', is 't.Contains(x)'.
        if (membership.Parameter is { } named && NameOfCollection(named) is { } collection)
        {
            var contains = new CallExpression(
                collection,
                "Contains",
                new EquatableArray<Expression>([membership.Operand]),
                membership.Location
            )
            {
                IsMembership = true,
            };

            return Translate(
                membership.Negated ? new NotExpression(contains, membership.Location) : contains,
                expected: null
            );
        }

        if (scope.IsKey(membership.Operand.Unwrapped))
        {
            var keyOperand = ReadWhole(membership.Operand);

            if (keyOperand?.Key is { } key)
            {
                var written = WrittenOperand(membership.Operand.Unwrapped) ?? "the reference";
                var part = key.SuggestedPart ?? key.KeyType.UniqueMembers[0];

                var advice = membership.Operand.Unwrapped is NameExpression { Segments.Count: > 1 }
                    ? $"name the part instead, as '{written}.{part} {(membership.Negated ? "not in" : "in")} …'"
                    : "compare a value part instead";

                scope.Report(
                    DiagnosticDescriptors.ReferenceComparedWithPlainValue,
                    membership.Location,
                    $"'{written}' holds a key of '{key.Entity.Model.Name}' ('{key.KeyType.Name}'), not a plain value; {advice}"
                );
            }

            return null;
        }

        var operand = Sought(membership.Operand, expected: null);

        if (operand is null)
        {
            return null;
        }

        if (!operand.Type.IsComparable)
        {
            scope.Unsupported(
                operand.Member,
                operand.Type,
                ComparisonOperator.Equal,
                membership.Location
            );

            return null;
        }

        return membership.Parameter is { } parameter
            ? InList(operand, parameter, membership.Negated)
            : InLiterals(operand, membership);
    }

    private NameExpression? NameOfCollection(ParameterExpression written)
    {
        var name = new NameExpression(
            new EquatableArray<NameSegment>([new NameSegment(written.Name, written.Location)]),
            written.Location
        );

        return
            scope.IsValueCollection(name)
            || scope.IsReadValues(name)
            || scope.TableCollectionOf(name) is not null
            ? name
            : null;
    }

    private Operand? InList(Operand operand, ParameterExpression parameter, bool negated)
    {
        var list = scope.ListParameter(parameter);

        if (list?.Sql is not ParamExpr bind)
        {
            return null;
        }

        if (operand.Type.MixesInstantWith(list.Type))
        {
            scope.Mixed(operand, list, parameter.Location);

            return null;
        }

        if (!operand.Type.IsCompatibleWith(list.Type))
        {
            scope.Incomparable(
                operand,
                list,
                parameter.Location,
                $"a value of type {operand.TypeName} cannot be in a list of {list.TypeName}{WithoutCast(operand.Type, list.Type)}"
            );

            return null;
        }

        var compared = operand.Type.ComparedWith(list.Type);

        var sql = new InListExpr(Compared(operand, list, compared), bind, negated, compared);

        return new Operand(sql, GoodbType.Bool) { Absence = operand.Absence };
    }

    private Operand? InLiterals(Operand operand, MembershipExpression membership)
    {
        var items = new List<SqlExpr>();
        var failed = false;

        foreach (var literal in membership.Items)
        {
            var item = Literal(literal, operand.Type, operand.Member);

            if (item is null)
            {
                failed = true;
                continue;
            }

            if (!operand.Type.IsCompatibleWith(item.Type))
            {
                scope.Invalid(
                    literal.Location,
                    $"a value of type {operand.TypeName} cannot be in a list of {item.TypeName}"
                );

                failed = true;
            }

            items.Add(item.Sql);
            RequireListed(operand, membership.Operand, literal);
        }

        if (failed)
        {
            return null;
        }

        var sql = new InExpr(operand.Sql, [.. items], membership.Negated, operand.Type);

        // An empty list has no value to compare with: the answer is the same where the operand is missing.
        var absence = items.Count == 0 ? Absence.None : operand.Absence;

        return new Operand(sql, GoodbType.Bool) { Absence = absence };
    }

    private Operand? Comparison(ComparisonExpression comparison)
    {
        if (
            scope.ReportsSelfComparison(
                comparison.Left,
                comparison.Right,
                comparison.Operator.Symbol(),
                comparison.Location
            )
        )
        {
            return null;
        }

        var isEquality =
            comparison.Operator is ComparisonOperator.Equal or ComparisonOperator.NotEqual;

        if (scope.IsKey(comparison.Left.Unwrapped) || scope.IsKey(comparison.Right.Unwrapped))
        {
            return Keys(comparison);
        }

        // A written value takes its type from the other side, so that side is translated first.
        var literalOnTheLeft = IsWritten(comparison.Left) && !IsWritten(comparison.Right);
        var first = literalOnTheLeft ? comparison.Right : comparison.Left;
        var second = literalOnTheLeft ? comparison.Left : comparison.Right;

        var firstOperand = Translate(first, expected: null);

        // No written value makes right a comparison that the type does not have, so that is said before its form.
        if (
            firstOperand is not null
            && IsWritten(second)
            && !Supports(firstOperand.Type, comparison.Operator)
        )
        {
            scope.Unsupported(
                firstOperand.Member,
                firstOperand.Type,
                comparison.Operator,
                comparison.Location
            );

            return null;
        }

        // Two literals each keep their own type: typing one by the other would make the order they are written matter.
        var expected = IsLiteral(first) && IsLiteral(second) ? null : firstOperand?.Type;
        var secondOperand = Translate(second, expected, firstOperand?.Member);

        if (firstOperand is null || secondOperand is null)
        {
            return null;
        }

        var left = literalOnTheLeft ? secondOperand : firstOperand;
        var right = literalOnTheLeft ? firstOperand : secondOperand;

        if (Compare(left, right, comparison.Operator, comparison.Location) is not { } sql)
        {
            return null;
        }

        // A value may well be below or above one that is not listed, and never equal to it.
        if (isEquality)
        {
            RequireListed(left, comparison.Left, comparison.Right);
            RequireListed(right, comparison.Right, comparison.Left);
        }

        return new Operand(sql, GoodbType.Bool) { Absence = left.Absence | right.Absence };
    }

    // Only a value as it is read is one of those listed: what is computed from it, such as its length, is another. And
    // only a value written alone is sought: what '??' or a choice falls back to may be meant to match no row.
    private void RequireListed(Operand member, Expression read, Expression value)
    {
        if (
            read.Unwrapped is NameExpression or ItemExpression
            && member.Member is { } held
            && member.Type == GoodbType.From(held.DslType)
            && value.Unwrapped is LiteralExpression
        )
        {
            scope.RequireListed(held, value);
        }
    }

    /// <summary>
    /// The condition that a column holds <paramref name="key"/>, or null after reporting why the two are not compared.
    /// </summary>
    public SqlExpr? Matches(Operand column, Operand key, LocationInfo location) =>
        Compare(column, key, ComparisonOperator.Equal, location);

    /// <summary>
    /// The comparison that tells whether <paramref name="key"/> comes before or after <paramref name="value"/>, or null
    /// after reporting why the two are not compared.
    /// </summary>
    public ComparisonExpr? Places(
        Operand key,
        ComparisonOperator side,
        Operand value,
        LocationInfo location
    ) => Compare(key, value, side, location);

    private ComparisonExpr? Compare(
        Operand left,
        Operand right,
        ComparisonOperator comparison,
        LocationInfo location
    )
    {
        if (scope.RefusesMissing(left, location) || scope.RefusesMissing(right, location))
        {
            return null;
        }

        if (left.Type.MixesInstantWith(right.Type))
        {
            scope.Mixed(left, right, location);

            return null;
        }

        if (!left.Type.IsCompatibleWith(right.Type))
        {
            if (scope.BoundAsText(left, right) is not { } asText)
            {
                scope.Incomparable(
                    left,
                    right,
                    location,
                    $"a value of type {left.TypeName} cannot be compared with a value of type {right.TypeName}{WithoutCast(left.Type, right.Type)}"
                );

                return null;
            }

            (left, right) = asText;
        }

        if (!Supports(left.Type, comparison))
        {
            scope.Unsupported(left.Member ?? right.Member, left.Type, comparison, location);

            return null;
        }

        var compared = left.Type.ComparedWith(right.Type);

        return new ComparisonExpr(
            Compared(left, right, compared),
            comparison,
            Compared(right, left, compared),
            compared
        );
    }

    private Operand? Literal(LiteralExpression literal, GoodbType? expected, PropertyModel? against)
    {
        var type = LiteralType(literal, expected);

        if (type is null)
        {
            scope.Refused(literal, expected, against);
            return null;
        }

        return Written(literal, type.Value);
    }

    // A literal as a value of 'type'. A whole number is also a constant, which what is computed from it needs.
    private Operand Written(LiteralExpression literal, GoodbType type)
    {
        var operand = scope.Literal(literal, type);

        return literal.Kind == LiteralKind.Number && type.IsInteger
            ? operand with
            {
                Constant = decimal.Parse(literal.Text, CultureInfo.InvariantCulture),
            }
            : operand;
    }

    // The type the literal has where 'expected' is wanted, or null when it cannot be one.
    private static GoodbType? LiteralType(LiteralExpression literal, GoodbType? expected)
    {
        switch (literal.Kind)
        {
            case LiteralKind.Boolean:
                return expected is null || expected == GoodbType.Bool ? GoodbType.Bool : null;
            case LiteralKind.Text:
                return LiteralTypes.OfText(literal.Text, expected);
            default:
                return LiteralTypes.OfNumber(literal.Text, expected);
        }
    }

    private static bool Supports(GoodbType type, ComparisonOperator comparison) =>
        comparison is ComparisonOperator.Equal or ComparisonOperator.NotEqual
            ? type.IsComparable
            : type.IsSortable;

    // Two numbers that only differ in that C# asks for a cast between them.
    private static string WithoutCast(GoodbType left, GoodbType right) =>
        left.IsNumeric && right.IsNumeric
            ? ", which C# does not compare without a cast"
            : string.Empty;

    // Whether every value it can have is written in the unit, so that it has none of the types of the schema.
    private static bool IsWritten(Expression expression) =>
        expression switch
        {
            LiteralExpression => true,
            GroupedExpression x => IsWritten(x.Inner),
            NegationExpression x => IsWritten(x.Operand),
            PrefixExpression x => IsWritten(x.Operand),
            BitExpression x => IsWritten(x.Left) && IsWritten(x.Right),
            ArithmeticExpression x => IsWritten(x.Left) && IsWritten(x.Right),
            NullExpression => true,
            ChoiceExpression x => IsWritten(x.Then) && IsWritten(x.Otherwise),
            _ => false,
        };

    internal static bool IsLiteral(Expression expression) =>
        expression is LiteralExpression
        || (expression is GroupedExpression group && IsLiteral(group.Inner));

    private static string PlainValueComparisonProblem(
        ComparisonExpression comparison,
        Operand left,
        Operand right,
        bool hasParameters
    )
    {
        var leftIsKey = left.Key is not null;
        var key = leftIsKey ? left.Key! : right.Key!;
        var keySide = leftIsKey ? comparison.Left.Unwrapped : comparison.Right.Unwrapped;
        var otherSide = leftIsKey ? comparison.Right.Unwrapped : comparison.Left.Unwrapped;
        var otherOperand = leftIsKey ? right : left;
        var keyWritten = WrittenOperand(keySide) ?? "this expression";
        var keyName = key.KeyType.Name;
        var entityName = key.Entity.Model.Name;

        if (keySide is NameExpression { Segments.Count: > 1 } reference)
        {
            var part = key.SuggestedPart ?? key.KeyType.UniqueMembers[0];
            var keyMember = $"{reference.Path}.{part}";
            var symbol = comparison.Operator.Symbol();

            if (WrittenOperand(otherSide) is { } other)
            {
                var suggestion = leftIsKey
                    ? $"{keyMember} {symbol} {other}"
                    : $"{other} {symbol} {keyMember}";

                var paramHint =
                    hasParameters && otherSide is ParameterExpression
                        ? key.KeyType.IsPrimary
                            ? $", or declare '{other}' as '{entityName}'"
                            : $", or declare '{other}' as '{entityName} by ({string.Join(", ", key.KeyType.UniqueMembers)})'"
                        : string.Empty;

                return $"'{reference.Path}' holds a key of '{entityName}' ('{keyName}'), not a plain '{otherOperand.DeclaredType}'; write '{suggestion}'{paramHint}";
            }

            var parameterSuffix = hasParameters ? ", or pass a key parameter" : string.Empty;

            return $"'{reference.Path}' holds a key of '{entityName}' ('{keyName}'), not a plain '{otherOperand.DeclaredType}'; compare a part such as '{keyMember}' instead{parameterSuffix}";
        }

        return $"'{keyWritten}' holds a key of '{entityName}' ('{keyName}'), not a plain '{otherOperand.DeclaredType}'; compare it with a key of the same type";
    }

    private static string? WrittenOperand(Expression expression) =>
        expression switch
        {
            NameExpression name => name.Path,
            ParameterExpression parameter => parameter.Name,
            SessionExpression session => $"{SessionExpression.Prefix}{session.Name}",
            _ => null,
        };
}
