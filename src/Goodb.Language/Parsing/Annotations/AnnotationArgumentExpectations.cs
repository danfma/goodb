using System.Linq;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Resolves what the parser expects at a cursor inside an annotation's declaration or parentheses (039).
/// </summary>
internal static class AnnotationArgumentExpectations
{
    /// <summary>
    /// Records what is expected at the cursor among <paramref name="annotations"/> over <paramref name="target"/>
    /// (or <see langword="null"/> when no declaration follows yet).
    /// </summary>
    public static void ExpectAt(
        TokenStream tokens,
        IReadOnlyList<Annotation> annotations,
        AnnotationTarget? target,
        bool allowsArguments = true
    )
    {
        var asked = annotations.FirstOrDefault(x => x.Cursor != AnnotationCursor.None);

        if (asked is null)
        {
            return;
        }

        var asksForArgument = asked.AsksForAnArgument || asked.Cursor == AnnotationCursor.Condition;

        if (!asksForArgument)
        {
            tokens.Asked?.Takes(
                new ExpectedAnnotation(
                    target,
                    [.. annotations.Where(x => x != asked).Select(x => x.Name)],
                    asked.DatabaseWritten
                )
                {
                    IsRule = target?.IsRuleBlock == true || asked.IsRule,
                }
            );

            return;
        }

        var definition = AnnotationCatalog.Find(asked.Name);

        if (
            !allowsArguments
            || (
                target is null
                && definition is { HasCondition: false }
                && !AllowsEntityIndexOptions(asked, target)
                && (
                    asked.Cursor == AnnotationCursor.Condition
                    || asked.IsConditional
                    || asked.Arguments.Any(x =>
                        x.Name is AnnotationArguments.Include or CheckLanguage.Argument
                    )
                )
            )
            || (
                target is not null
                && definition is not null
                && !AcceptsArgumentsOn(definition, asked, target)
            )
            // A rule of an entity left in front of it is ORM105: nothing that is written inside it would build (085).
            || (
                target is { IsEntity: true, IsRuleBlock: false }
                && EntityRulePlacement.StandsOutsideRules(asked)
            )
        )
        {
            tokens.Asked?.Takes(new ExpectedWords([]));

            return;
        }

        var entity = target is null ? string.Empty : target.Entity ?? target.Name;
        tokens.Asked?.Replay(Declared(asked.Captured, entity, target));
        tokens.Asked?.Takes(ArgumentOf(definition, asked, entity, target));
    }

    // A check was read before its declaration: who says what a function may stand beside asks the types of its members.
    private static CapturedExpectations? Declared(
        CapturedExpectations? captured,
        string entity,
        AnnotationTarget? target
    ) =>
        captured is null
            ? null
            : captured with
            {
                Expected =
                [
                    .. captured.Expected.Select(x =>
                        x is ExpectedCheckFunction function
                            ? function with
                            {
                                Entity = entity,
                                ScalarType =
                                    target?.Kind == DeclarationKind.Scalar
                                        ? target.ValueType
                                        : null,
                            }
                            : x
                    ),
                ],
            };

    private static Expectation ArgumentOf(
        AnnotationDefinition? definition,
        Annotation annotation,
        string entity,
        AnnotationTarget? target
    )
    {
        if (annotation.Cursor == AnnotationCursor.AfterArgument)
        {
            return new ExpectedWords([]);
        }

        if (annotation.Cursor == AnnotationCursor.SessionValue)
        {
            return annotation.Arguments.Count == 0
                ? new ExpectedSessionValue(IsAfterPrefix: true)
                {
                    Module = annotation.ModuleWritten,
                    TargetType = target?.ValueType,
                    DefaultReferenceType = target?.ReferenceType,
                }
                : new ExpectedWords([]);
        }

        if (annotation is { Cursor: AnnotationCursor.ModuleFunction, ModuleWritten: { } module })
        {
            var isOfIndex = TakesCallAsMember(annotation);

            return annotation.Arguments.Count == 0 || isOfIndex
                ? new ExpectedFunction(module)
                {
                    DefaultValueType = target?.ValueType,
                    IsDefaultNullable = target?.IsNullable == true,
                    DefaultReferenceType = target?.ReferenceType,
                    IsOfIndex = isOfIndex,
                    IsOfDefault = !isOfIndex,
                }
                : new ExpectedWords([]);
        }

        if (annotation.Arguments is [.., { IsOfCall: true, ExpectsClosing: var isClosing }])
        {
            return isClosing
                ? new ExpectedWords([])
                : new ExpectedMemberName(entity) { IsOfCall = true };
        }

        if (annotation.Name == AnnotationCatalog.WhenDeleted)
        {
            return annotation.Arguments.Count == 0
                ? new ExpectedWhenDeleted()
                : new ExpectedWords([]);
        }

        if (annotation.Name == AnnotationCatalog.CheckedAt)
        {
            return new ExpectedWords(
                annotation.Arguments.Count == 0 ? [CheckTimeWords.Commit] : []
            );
        }

        if (
            annotation.Arguments
            is [.., { Name: { } argumentName, Kind: TokenKind.Cursor } cursorArgument]
        )
        {
            return NamedArgumentValueOf(
                definition,
                annotation,
                entity,
                target,
                argumentName,
                cursorArgument
            );
        }

        return MemberOrOptionExpectationOf(definition, annotation, entity, target);
    }

    private static Expectation MemberOrOptionExpectationOf(
        AnnotationDefinition? definition,
        Annotation annotation,
        string entity,
        AnnotationTarget? target
    )
    {
        var isInCondition = annotation.Cursor == AnnotationCursor.Condition;

        if (isInCondition && target?.Kind == DeclarationKind.Scalar)
        {
            return new ExpectedWords([]);
        }

        var lacksPositional =
            definition is not null
            && AnnotationPlacement.LacksPositionalArgument(definition, annotation, target);

        var written = annotation.Arguments.Where(x => x.Name is not null).ToList();
        var isDefault = definition?.CallsFunctions == true && annotation.Arguments.Count == 0;

        var takesMembers =
            definition is not null
            && target is not null
            && AnnotationPlacement.TakesMembers(definition, target);

        var isOfIndex = !isInCondition && definition?.Name == AnnotationCatalog.Index;

        var before = annotation
            .Arguments.Where(x => x is { Name: null, Kind: not TokenKind.Cursor })
            .Select(x => x.Value)
            .ToList();

        return new ExpectedMemberName(entity)
        {
            // The condition stands before them, and so do required positional arguments.
            ArgumentNames =
                definition is null || isInCondition || lacksPositional
                    ? []
                    :
                    [
                        .. AnnotationArguments
                            .NamedArgumentsOf(definition, annotation, target)
                            .Where(x => written.All(a => a.Name != x))
                            .Where(x => IsStillOffered(definition, x, annotation, written, target)),
                    ],
            // Members are offered only in conditions or in member-taking annotations over an entity before named arguments.
            IsNamed =
                !isInCondition && (!takesMembers || written.Count > 0 || annotation.IsConditional),
            Written = annotation.OtherMembers,
            WrittenBefore = before,
            Brought = isOfIndex ? before : [],
            IsDefaultValue = isDefault,
            DefaultValueType = isDefault ? target?.ValueType : null,
            IsDefaultNullable = isDefault && target?.IsNullable == true,
            DefaultReferenceType = isDefault ? target?.ReferenceType : null,
            IsOfKey =
                !isInCondition
                && !annotation.IsConditional
                && definition?.Constraint is ConstraintKind.Primary or ConstraintKind.Unique,
            IsOfIndex = isOfIndex,
            TakesCall =
                !isInCondition
                && target is { IsEntity: true, IsOfAView: false }
                && TakesCallAsMember(annotation),
            IsInCondition = isInCondition,
            ArgumentType = CheckFunctionOf(annotation)?.ArgumentType,
            AddedTo = CheckFunctionOf(annotation)?.AddedTo,
            ReadsParts = isInCondition && definition?.Name != AnnotationCatalog.Policy,
        };
    }

    private static ExpectedCheckFunction? CheckFunctionOf(Annotation annotation) =>
        annotation.Captured?.Expected.OfType<ExpectedCheckFunction>().FirstOrDefault();

    // An index calls a function where it is written over its members, before what has a name (101).
    private static bool TakesCallAsMember(Annotation annotation) =>
        annotation is { IsRule: true, IsConditional: false }
        && (annotation.Name is AnnotationCatalog.Index or AnnotationCatalog.Unique)
        && annotation.Arguments.All(x => x.Name is null);

    // What stands after '<name>:' in an annotation: only closed option sets or member lists offer items; literal
    // arguments and parenthesized lists where only scalars are valid offer nothing.
    private static Expectation NamedArgumentValueOf(
        AnnotationDefinition? definition,
        Annotation annotation,
        string entity,
        AnnotationTarget? target,
        string argumentName,
        AnnotationArgument cursorArgument
    )
    {
        if (
            definition is null
            || cursorArgument.Listed is not null
            || cursorArgument.ExpectsClosing
            || annotation.Arguments.Count(x => x.Name == argumentName) > 1
            || AnnotationPlacement.LacksPositionalArgument(definition, annotation, target)
        )
        {
            return new ExpectedWords([]);
        }

        if (definition.Name == AnnotationCatalog.Policy)
        {
            return argumentName switch
            {
                AnnotationCatalog.Command when AcceptsPolicyCommand(annotation) =>
                    new ExpectedPolicyCommand(),
                AnnotationCatalog.Force when AcceptsPolicyForce(annotation) =>
                    new ExpectedPolicyForce(),
                _ => new ExpectedWords([]),
            };
        }

        if (
            definition.Name == AnnotationCatalog.ColumnType
            && argumentName == AnnotationArguments.Force
            && annotation.Database is not null
        )
        {
            return new ExpectedColumnTypeForce();
        }

        if (
            argumentName == CheckLanguage.Argument
            && (
                definition.Constraint == ConstraintKind.Check
                || (
                    AnnotationArguments.IsIndex(definition, annotation)
                    && AllowsEntityIndexOptions(annotation, target)
                )
            )
        )
        {
            return new ExpectedCheckLanguage(AllowsSql: target?.Kind != DeclarationKind.Scalar);
        }

        if (
            argumentName == AnnotationArguments.DistinctNulls
            && definition.Name == AnnotationCatalog.Unique
            && AllowsEntityIndexOptions(annotation, target)
        )
        {
            return new ExpectedWords(["true", "false"]);
        }

        if (
            argumentName == AnnotationArguments.AcrossTenants
            && definition.Name is AnnotationCatalog.Unique or AnnotationCatalog.NoOverlap
            && AllowsAcrossTenants(annotation, target)
        )
        {
            return new ExpectedWords(["true"]);
        }

        if (AnnotationArguments.IsIndex(definition, annotation) && annotation.Database is not null)
        {
            return argumentName switch
            {
                AnnotationArguments.IncludesEnd
                    when definition.Name == AnnotationCatalog.NoOverlap
                        && AllowsEntityIndexOptions(annotation, target) => new ExpectedWords([
                    "true",
                    "false",
                ]),
                AnnotationArguments.Include
                or AnnotationArguments.Per when AllowsEntityIndexOptions(annotation, target) =>
                    new ExpectedMemberName(entity)
                    {
                        Written = annotation.OtherMembers,
                        IsIncluded = argumentName == AnnotationArguments.Include,
                        Brought =
                            argumentName == AnnotationArguments.Include
                                ? annotation.OtherMembers
                                : [],
                    },
                AnnotationArguments.Using when definition.Name != AnnotationCatalog.NoOverlap =>
                    new ExpectedIndexAccessMethod(),
                _ => new ExpectedWords([]),
            };
        }

        return new ExpectedWords([]);
    }

    // An unresolved member type (e.g. a scalar not yet declared) is parsed as a Reference without a ValueType;
    // '@default(...)' stays open to resolution in Completions, which suppresses items if the type is a declared entity.
    private static bool AcceptsArgumentsOn(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (
            target.IsInRecord
            && (
                target.IsRuleBlock
                || definition.Name
                    is AnnotationCatalog.Default
                        or AnnotationCatalog.Generated
                        or AnnotationCatalog.Index
                || definition.Constraint
                    is ConstraintKind.Primary
                        or ConstraintKind.Unique
                        or ConstraintKind.Concurrency
            )
        )
        {
            return false;
        }

        if (
            definition is { HasCondition: false }
            && annotation.Cursor == AnnotationCursor.Condition
            && AnnotationPlacement.LacksPositionalArgument(definition, annotation, target)
        )
        {
            return false;
        }

        if (
            !target.IsEntity
            && definition.Name is AnnotationCatalog.Unique or AnnotationCatalog.Index
            && (
                annotation.Cursor == AnnotationCursor.Condition
                || annotation.IsConditional
                || annotation.Arguments.Any(x =>
                    x.Name is AnnotationArguments.Include or CheckLanguage.Argument
                )
            )
        )
        {
            return false;
        }

        if (
            !target.IsEntity
            && definition.Constraint is { } kind
            && ConstraintShape.TakesNoValueArguments(kind)
            && annotation.Arguments.Any(x => x.Name is null)
        )
        {
            return false;
        }

        if (
            definition.Name == AnnotationCatalog.Default
            && target.Kind == DeclarationKind.Reference
            && target.ValueType is null
        )
        {
            return true;
        }

        return DeclarationAnnotations.AppliesToTarget(definition, target)
            && (
                target.IsEntity
                || AnnotationPlacement.Refusal(definition, annotation, target) is null
            );
    }

    // 'where:' is written once and never on a scalar, 'using:' and 'include:' are of an index of PostgreSQL alone,
    // 'to:' and 'for:' belong to '@postgres::policy' ('for:' needs 'to:', 069), 'force:' belongs to a general
    // '@postgres::policy' without 'to:' (082) or to '@postgres::column_type' (079).
    private static bool IsStillOffered(
        AnnotationDefinition definition,
        string argument,
        Annotation annotation,
        IReadOnlyList<AnnotationArgument> written,
        AnnotationTarget? target
    ) =>
        argument switch
        {
            AnnotationArguments.Where => !annotation.IsConditional
                && AllowsEntityIndexOptions(annotation, target),
            CheckLanguage.Argument => definition.Constraint == ConstraintKind.Check
                || AllowsEntityIndexOptions(annotation, target),
            AnnotationArguments.DistinctNulls => AllowsEntityIndexOptions(annotation, target),
            AnnotationArguments.AcrossTenants => AllowsAcrossTenants(annotation, target),
            AnnotationArguments.Using => annotation.Database is not null,
            AnnotationArguments.Include
            or AnnotationArguments.Per
            or AnnotationArguments.IncludesEnd => annotation.Database is not null
                && AllowsEntityIndexOptions(annotation, target),
            AnnotationCatalog.Roles => annotation.Database is not null
                && !written.Any(x => x.Name == AnnotationCatalog.Force),
            AnnotationCatalog.Command => AcceptsPolicyCommand(annotation),
            AnnotationCatalog.Force => definition.Name == AnnotationCatalog.ColumnType
                ? annotation.Database is not null
                : AcceptsPolicyForce(annotation),
            _ => true,
        };

    // Entity-only index options ('where:', 'include:', 'language:' on '@index') are valid only on an entity rule or
    // in a dangling annotation once at least one positional member column has been written (085).
    private static bool AllowsEntityIndexOptions(Annotation annotation, AnnotationTarget? target) =>
        target is { IsEntity: true }
        || (target is null && annotation.Arguments.Any(x => x.Name is null));

    // A view has no policy whose warning it would silence (118).
    private static bool AllowsAcrossTenants(Annotation annotation, AnnotationTarget? target) =>
        target is not { IsOfAView: true } && AllowsEntityIndexOptions(annotation, target);

    private static bool AcceptsPolicyCommand(Annotation annotation) =>
        annotation.Database is not null
        && annotation.Arguments.Any(x => x.Name == AnnotationCatalog.Roles)
        && !annotation.Arguments.Any(x => x.Name == AnnotationCatalog.Force);

    private static bool AcceptsPolicyForce(Annotation annotation) =>
        annotation.Database is not null
        && !annotation.Arguments.Any(x => x.Name == AnnotationCatalog.Roles)
        && !annotation.Arguments.Any(x => x.Name == AnnotationCatalog.Command);
}
