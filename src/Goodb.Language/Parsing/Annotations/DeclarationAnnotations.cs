using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Turns the annotations of one declaration into what they say, refusing those that say nothing there.</summary>
internal static class DeclarationAnnotations
{
    public static DeclaredAnnotations Read(
        TokenStream tokens,
        IReadOnlyList<Annotation> annotations,
        AnnotationTarget target
    )
    {
        var constraints = new List<ConstraintModel>();
        var policies = new List<PolicyModel>();
        var indexes = new List<IndexModel>();

        var declared = new DeclaredAnnotations(constraints)
        {
            Policies = policies,
            Indexes = indexes,
        };

        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        if (tokens.Asked is not null)
        {
            AnnotationArgumentExpectations.ExpectAt(tokens, annotations, target);
        }

        foreach (var annotation in annotations)
        {
            // One whose name is still being asked for declares nothing.
            if (annotation.Cursor is AnnotationCursor.Name or AnnotationCursor.DatabaseName)
            {
                continue;
            }

            if (Admit(tokens, annotation, target, seen) is not { } definition)
            {
                continue;
            }

            var positional = annotation.Arguments.Where(x => x.Name is null).ToList();

            if (AnnotationArguments.IsIndex(definition, annotation))
            {
                if (IndexOf(tokens, definition, annotation, target) is { } index)
                {
                    indexes.Add(index);
                }
            }
            else if (definition.Constraint is { } kind)
            {
                if (ConstraintOf(tokens, kind, annotation, target) is { } constraint)
                {
                    constraints.Add(constraint);
                }
            }
            else if (definition.Name == AnnotationCatalog.Policy)
            {
                policies.Add(
                    new PolicyModel(
                        annotation.Check!,
                        Named(annotation, "name"),
                        annotation.Database,
                        annotation.Location
                    )
                    {
                        Roles = RolesOf(tokens, annotation),
                        Command = CommandOf(tokens, annotation),
                        IsOfRoles = annotation.Arguments.Any(x =>
                            x.Name == AnnotationCatalog.Roles
                        ),
                        IsForced = ForceOf(tokens, annotation),
                    }
                );
            }
            else if (definition.Name == AnnotationCatalog.Setting)
            {
                // Read with the other names of the module, before any file is (FileDeclarations).
            }
            else if (definition.Name == AnnotationCatalog.Generated)
            {
                declared = declared with { IsGenerated = true };
            }
            else if (definition.Name == AnnotationCatalog.Materialized)
            {
                declared = declared with { IsMaterialized = true };
            }
            else if (definition.Name == AnnotationCatalog.Pure)
            {
                declared = declared with { IsPure = true };
            }
            else if (definition.Name == AnnotationCatalog.Stored)
            {
                declared = declared with
                {
                    Stored = new DeclaredStorage(
                        positional.FirstOrDefault()?.Expression,
                        annotation.Location
                    ),
                };
            }
            else if (definition.Name == AnnotationCatalog.Default)
            {
                declared = declared with
                {
                    Default = DefaultOf(positional[0], annotation.Location),
                };
            }
            else if (definition.Name == AnnotationCatalog.ColumnType)
            {
                declared = declared with { ColumnType = ColumnTypeOf(tokens, annotation) };
            }
            else if (definition.Name == AnnotationCatalog.CSharp)
            {
                declared = declared with { CSharp = CSharpTypeOf(tokens, annotation) };
            }
            else if (definition.Name == AnnotationCatalog.WhenDeleted)
            {
                declared = declared with { DeleteRule = DeleteRuleOf(tokens, annotation, target) };
            }
            else if (definition.Name == AnnotationCatalog.CheckedAt)
            {
                declared = declared with
                {
                    CheckedAtCommitLocation = CheckedAtCommitLocationOf(tokens, annotation, target),
                };
            }
            else if (definition.Name == AnnotationCatalog.ForeignKey)
            {
                declared = declared with
                {
                    ForeignKeyName = ForeignKeyNameOf(tokens, annotation, target),
                };
            }
            else if (definition.Name == AnnotationCatalog.Column)
            {
                declared = declared with { Column = TextLiteral.DecodeSchema(positional[0].Value) };
            }
            else if (definition.Name == AnnotationCatalog.Schema)
            {
                declared = declared with { Schema = ModuleSchema(tokens, annotation) };
            }
            else
            {
                declared = declared with
                {
                    Table =
                        positional.Count == 0
                            ? null
                            : TextLiteral.DecodeSchema(positional[0].Value),
                    Schema = Named(annotation, AnnotationCatalog.Schema),
                };
            }
        }

        return declared;
    }

    // The name that is meant is written as it has to be where the misspelt one stands, which may not be as that one was.
    private static string Suggested(Annotation annotation, AnnotationTarget target, string meant)
    {
        var isRule =
            RuleNaming.IsEntityRule(meant) && (annotation.IsNamedAsRule || target.IsEntity);

        return !isRule && annotation.IsNamedAsRule && AnnotationCatalog.IsOfAMember(meant)
            ? $"'@{meant}' after the type of a member"
            : RuleNaming.Quoted(isRule, meant);
    }

    // Null once what is wrong with '@when_deleted' is said (ORM595).
    private static DeclaredDeleteRule? DeleteRuleOf(
        TokenStream tokens,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (
            annotation.Arguments.Count != 1
            || annotation.Arguments[0].Name is not null
            || annotation.Arguments[0].Kind != TokenKind.Identifier
            || DeleteRuleWords.Named(annotation.Arguments[0].Value) is not { } rule
        )
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidWhenDeleted,
                annotation.Location,
                target.Name,
                "expected 'delete', 'null' or 'restrict', as in '@when_deleted(delete)', '@when_deleted(null)' or '@when_deleted(restrict)'"
            );

            return null;
        }

        return new DeclaredDeleteRule(rule, annotation.Location);
    }

    // Null once what is wrong with '@checked_at' is said (ORM684).
    private static LocationInfo? CheckedAtCommitLocationOf(
        TokenStream tokens,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (
            !annotation.EndsInComma
            && annotation.Arguments
                is [{ Name: null, Kind: TokenKind.Identifier, Value: CheckTimeWords.Commit }]
        )
        {
            return annotation.Location;
        }

        tokens.Report(
            DiagnosticDescriptors.InvalidCheckedAt,
            annotation.Location,
            target.Name,
            "expected 'commit', as in '@checked_at(commit)'; leave the annotation out for a foreign key that each statement checks"
        );

        return null;
    }

    // Null once what is wrong with '@foreign_key' is said (ORM625).
    private static WrittenForeignKeyName? ForeignKeyNameOf(
        TokenStream tokens,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (
            annotation.EndsInComma
            || annotation.Arguments
                is not [{ Name: AnnotationArguments.Name, Kind: TokenKind.String } argument]
        )
        {
            return RefuseForeignKeyName(
                tokens,
                annotation,
                target,
                "it takes the name of the foreign key and nothing else, as in '@foreign_key(name: \"fk_booking_room\")'; "
                    + "the columns and the target are those of the reference, and '@when_deleted' says the delete rule"
            );
        }

        var text = TextLiteral.DecodeSchema(argument.Value);

        if (DatabaseIdentifier.Read(text, out var problem) is not { } name)
        {
            return RefuseForeignKeyName(tokens, annotation, target, problem!);
        }

        if (name.LimitOfPostgreSql is { } limit)
        {
            tokens.ReportLimitOfPostgreSql(
                DiagnosticDescriptors.InvalidForeignKeyName,
                annotation.Location,
                target.Name,
                limit
            );
        }

        return new WrittenForeignKeyName(name, annotation.Location);
    }

    private static WrittenForeignKeyName? RefuseForeignKeyName(
        TokenStream tokens,
        Annotation annotation,
        AnnotationTarget target,
        string fault
    )
    {
        tokens.Report(
            DiagnosticDescriptors.InvalidForeignKeyName,
            annotation.Location,
            target.Name,
            fault
        );

        return null;
    }

    // Null once what is wrong with it is said.
    private static DeclaredColumnType? ColumnTypeOf(TokenStream tokens, Annotation annotation)
    {
        var text = TextLiteral.DecodeSchema(annotation.Arguments[0].Value);

        if (annotation.Database is null)
        {
            tokens.Report(
                DiagnosticDescriptors.ColumnTypeWithoutDatabase,
                annotation.Location,
                text
            );

            return null;
        }

        if (DatabaseColumnType.From(text) is not { } type)
        {
            tokens.Report(DiagnosticDescriptors.InvalidColumnType, annotation.Location, text);

            return null;
        }

        return new DeclaredColumnType(type, annotation.Location)
        {
            IsForced = annotation.Arguments.Any(x =>
                x.Name == AnnotationArguments.Force && x.Value == "true"
            ),
        };
    }

    // Null once a name that is none of C# is said: that of the type, or of what converts it.
    private static DeclaredCSharpType? CSharpTypeOf(TokenStream tokens, Annotation annotation)
    {
        var type = TextLiteral.DecodeSchema(annotation.Arguments.First(x => x.Name is null).Value);
        var converter = Named(annotation, AnnotationArguments.Converter) ?? type;
        var faulty = new[] { type, converter }.FirstOrDefault(x => !CSharpType.IsQualifiedName(x));

        if (faulty is not null)
        {
            tokens.Report(DiagnosticDescriptors.InvalidCSharpName, annotation.Location, faulty);

            return null;
        }

        return new DeclaredCSharpType(type, converter);
    }

    /// <summary>
    /// Whether an annotation (or rule inside <c>rules</c>) may be written over <paramref name="target"/> beside those
    /// that it has.
    /// </summary>
    public static bool Offers(
        AnnotationDefinition definition,
        AnnotationTarget target,
        IReadOnlyCollection<string> written
    ) =>
        AppliesToTarget(definition, target)
        && !(target.IsOfAView && ViewRulesBlock.IsOfATableAlone(definition.Name))
        && (!target.IsEntity || target.IsRuleBlock || definition.Name == AnnotationCatalog.Table)
        && (MayRepeat(definition, target) || !written.Contains(definition.Name));

    /// <summary>Whether <paramref name="definition"/> may stand on <paramref name="target"/> at all.</summary>
    public static bool AppliesToTarget(AnnotationDefinition definition, AnnotationTarget target) =>
        !(IsOfOneValue(definition) && target.Kind == DeclarationKind.ValueCollection)
        && AnnotationPlacement.Refusal(definition, Unwritten(definition, target), target) is null;

    /// <summary>Whether the annotation says nothing without arguments where it stands.</summary>
    public static bool NeedsArguments(AnnotationDefinition definition, AnnotationTarget target) =>
        definition.IsArgumentRequired
        || definition.Name == AnnotationCatalog.ForeignKey
        || (target.IsEntity && definition.Constraint is not null)
        // Its expression is what it says.
        || definition.Constraint == ConstraintKind.Check
        || AnnotationArguments.Fault(definition, Unwritten(definition, target, []), target)
            is not null;

    // The annotation as it would be written there: over an entity, a key names its members.
    private static Annotation Unwritten(AnnotationDefinition definition, AnnotationTarget target) =>
        Unwritten(
            definition,
            target,
            target.IsEntity ? [new AnnotationArgument(null, "member", TokenKind.Identifier)] : []
        );

    private static Annotation Unwritten(
        AnnotationDefinition definition,
        AnnotationTarget target,
        AnnotationArgument[] arguments
    ) =>
        new(
            definition.Name,
            new EquatableArray<AnnotationArgument>(arguments),
            Check: null,
            "@" + definition.Name,
            default!,
            EndsInComma: false,
            IsMalformed: false
        );

    // Said here for a module; the names of an entity and its members are judged with its table.
    private static string ModuleSchema(TokenStream tokens, Annotation annotation)
    {
        var name = TextLiteral.DecodeSchema(annotation.Arguments[0].Value);

        if (name.Any(CSharpLexicalRules.IsNewLine))
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                "a database name cannot hold a line break"
            );
        }

        return name;
    }

    // What is known, stands where it has a meaning, is not there already and has its arguments.
    private static AnnotationDefinition? Admit(
        TokenStream tokens,
        Annotation annotation,
        AnnotationTarget target,
        HashSet<string> seen
    )
    {
        if (
            RemovedAnnotationNames.Is(annotation)
            || (annotation.Name == AnnotationCatalog.ForeignKey && target.IsEntity)
        )
        {
            RemovedAnnotationNames.Refuse(tokens, annotation);

            return null;
        }

        if (AnnotationCatalog.Find(annotation.Name) is not { } definition)
        {
            tokens.Report(
                DiagnosticDescriptors.UnknownAnnotation,
                annotation.Location,
                RuleNaming.Quoted(annotation.IsNamedAsRule, annotation.Name),
                Suggested(annotation, target, AnnotationCatalog.ClosestTo(annotation.Name))
            );

            return null;
        }

        if (IsOfOneValue(definition) && target.Kind == DeclarationKind.ValueCollection)
        {
            tokens.Report(
                DiagnosticDescriptors.ConstraintOfOneValue,
                annotation.Location,
                RuleNaming.Quoted(annotation.IsNamedAsRule, definition.Name),
                target.Name
            );

            return null;
        }

        // Before its place is judged: on a member, ORM624 would show a rule that a migration refuses too (118).
        if (
            tokens.IsMigration
            && annotation is { IsAcrossTenants: true, IsMalformed: false }
            && definition.Name is AnnotationCatalog.Unique or AnnotationCatalog.NoOverlap
        )
        {
            tokens.Report(
                DiagnosticDescriptors.NeedlessAcrossTenants,
                annotation.Location,
                RuleNaming.Quoted(annotation.IsNamedAsRule, definition.Name),
                "a migration, which holds no rule against a policy"
            );

            return null;
        }

        if (EntityRulePlacement.RefuseMemberOptionsInRules(tokens, definition, annotation, target))
        {
            return null;
        }

        if (AnnotationPlacement.Refusal(definition, annotation, target) is { } refusal)
        {
            tokens.Report(
                definition.Name == AnnotationCatalog.ForeignKey
                    ? DiagnosticDescriptors.MisplacedForeignKeyName
                    : DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                refusal
            );

            return null;
        }

        if (
            !AnnotationArguments.IsIndex(definition, annotation)
            && !MayRepeat(definition, target)
            && !seen.Add(definition.Name)
        )
        {
            tokens.Report(
                DiagnosticDescriptors.RepeatedAnnotation,
                annotation.Location,
                RuleNaming.Quoted(annotation.IsNamedAsRule, definition.Name),
                target.Name
            );

            return null;
        }

        // What is wrong with it is said; its arguments are not all there to be judged.
        if (annotation.IsMalformed)
        {
            return null;
        }

        if (definition.Name == AnnotationCatalog.Unique && RemovedNullsArgument.Is(annotation))
        {
            RemovedNullsArgument.Refuse(tokens, annotation);

            return null;
        }

        if (definition.Name == AnnotationCatalog.NoOverlap && annotation.Database is null)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                AnnotationCatalog.NoOverlapOfPostgreSqlAlone(
                    annotation.IsNamedAsRule,
                    AnnotationCatalog.NoOverlap
                )
            );

            return null;
        }

        if (AnnotationArguments.IsOfAnIndexOnAConstraint(definition, annotation))
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidIndexOption,
                annotation.Location,
                "'using:' and 'include:' are of PostgreSQL alone: write them on "
                    + RuleNaming.Quoted(annotation.IsNamedAsRule, "postgres::index")
            );

            return null;
        }

        if (AnnotationArguments.Fault(definition, annotation, target) is { } fault)
        {
            tokens.Report(
                DiagnosticDescriptors.WrongAnnotationArguments,
                annotation.Location,
                RuleNaming.Quoted(annotation.IsNamedAsRule, definition.Name),
                fault
            );

            return null;
        }

        return definition;
    }

    // Sorted, since the order in which roles are named says nothing. What is wrong with them is reported, and the
    // policy stays one of roles, so that nothing else is said of it as of a policy for every role.
    private static EquatableArray<RoleName> RolesOf(TokenStream tokens, Annotation annotation)
    {
        var argument = annotation.Arguments.FirstOrDefault(x => x.Name == AnnotationCatalog.Roles);

        if (argument is null)
        {
            return new EquatableArray<RoleName>([]);
        }

        var written = argument.Listed is { } listed ? [.. listed] : new[] { argument };
        var roles = new List<RoleName>();

        foreach (var text in written)
        {
            // What is no text names no role.
            var name =
                text.Kind == TokenKind.String ? TextLiteral.DecodeSchema(text.Value) : string.Empty;

            if (!RoleName.TryFrom(name, out var role, out var fault))
            {
                Refuse(tokens, annotation, fault);
            }
            else if (roles.Contains(role))
            {
                Refuse(tokens, annotation, $"the role '{name}' is named twice");
            }
            else
            {
                roles.Add(role);

                if (role.LimitOfPostgreSql is { } limit)
                {
                    tokens.ReportLimitOfPostgreSql(
                        DiagnosticDescriptors.InvalidPolicyRole,
                        annotation.Location,
                        limit
                    );
                }
            }
        }

        if (written.Length == 0)
        {
            Refuse(tokens, annotation, "'to:' names at least one role");
        }

        if (annotation.Database is null)
        {
            Refuse(
                tokens,
                annotation,
                "'to:' names a role of PostgreSQL: write 'postgres::policy(…, to: \"…\")'"
            );
        }

        return new EquatableArray<RoleName>([
            .. roles.OrderBy(x => x.Value, System.StringComparer.Ordinal),
        ]);
    }

    private static void Refuse(TokenStream tokens, Annotation annotation, string fault) =>
        tokens.Report(DiagnosticDescriptors.InvalidPolicyRole, annotation.Location, fault);

    // Null for a policy of every command, and, once what is wrong is reported, for one whose 'for:' cannot stand.
    private static PolicyCommand? CommandOf(TokenStream tokens, Annotation annotation)
    {
        var argument = annotation.Arguments.FirstOrDefault(x =>
            x.Name == AnnotationCatalog.Command
        );

        if (argument is null)
        {
            return null;
        }

        if (argument.Listed is not null)
        {
            return RefuseCommand(
                tokens,
                annotation,
                "'for:' takes one command; write one policy for each, each with its own 'name:'"
            );
        }

        var command =
            argument.Kind == TokenKind.String
                ? PolicyCommandWords.Named(TextLiteral.DecodeSchema(argument.Value))
                : null;

        if (command is null)
        {
            return RefuseCommand(
                tokens,
                annotation,
                $"'for:' takes one of {PolicyCommandWords.Listed}, in lower case"
            );
        }

        return annotation.Arguments.Any(x => x.Name == AnnotationCatalog.Roles)
            ? command
            : RefuseCommand(
                tokens,
                annotation,
                "'for:' needs 'to:': the policy without 'to:' keeps every role apart on every command, and one of a "
                    + "single command would leave the others open to all rows, or closed, with no word of it"
            );
    }

    private static PolicyCommand? RefuseCommand(
        TokenStream tokens,
        Annotation annotation,
        string fault
    )
    {
        tokens.Report(DiagnosticDescriptors.InvalidPolicyCommand, annotation.Location, fault);

        return null;
    }

    // True when 'force: true' is written on a general '@postgres::policy'; false once what is wrong is reported (082).
    private static bool ForceOf(TokenStream tokens, Annotation annotation)
    {
        var argument = annotation.Arguments.FirstOrDefault(x => x.Name == AnnotationCatalog.Force);

        if (argument is null)
        {
            return false;
        }

        if (
            argument.Listed is not null
            || argument.Kind != TokenKind.Identifier
            || argument.Value != "true"
        )
        {
            return RefuseForce(
                tokens,
                annotation,
                "'force:' takes 'true'; leave it out for a table whose owner is not held"
            );
        }

        if (annotation.Database is null)
        {
            return RefuseForce(
                tokens,
                annotation,
                "'force:' belongs to PostgreSQL alone: write 'postgres::policy(…, force: true)'"
            );
        }

        if (annotation.Arguments.Any(x => x.Name == AnnotationCatalog.Roles))
        {
            return RefuseForce(
                tokens,
                annotation,
                "'force:' belongs to a policy for every role, not one with 'to:'"
            );
        }

        return true;
    }

    private static bool RefuseForce(TokenStream tokens, Annotation annotation, string fault)
    {
        tokens.Report(DiagnosticDescriptors.InvalidPolicyForce, annotation.Location, fault);

        return false;
    }

    private static bool IsOfOneValue(AnnotationDefinition definition) =>
        definition.Constraint is not null
        || definition.Name is AnnotationCatalog.Generated or AnnotationCatalog.Default;

    private static bool MayRepeat(AnnotationDefinition definition, AnnotationTarget target) =>
        definition.Constraint == ConstraintKind.Check
        || definition.Name is AnnotationCatalog.Index or AnnotationCatalog.NoOverlap
        || (target.RepeatsConstraints && definition.Constraint is not null)
        || (definition.Constraint == ConstraintKind.Unique && target.IsEntity)
        || definition.Name == AnnotationCatalog.Policy;

    // Null once what is wrong with the SQL of a check is said.
    private static ConstraintModel? ConstraintOf(
        TokenStream tokens,
        ConstraintKind kind,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        var constraint = Constraint(kind, annotation, target);

        if (annotation.Sql is not { } text)
        {
            return constraint;
        }

        if (target.Kind == DeclarationKind.Scalar)
        {
            tokens.Report(DiagnosticDescriptors.SqlCheckOfScalar, annotation.Location, target.Name);

            return null;
        }

        return SqlOf(tokens, annotation, text, constraint.SqlName, "a check") is { } sql
            ? constraint with
            {
                Sql = sql,
            }
            : null;
    }

    // The SQL of a condition, of a check or of an index; null once what is wrong with it is said.
    private static CheckSql? SqlOf(
        TokenStream tokens,
        Annotation annotation,
        string text,
        string? name,
        string subject
    )
    {
        if (name is null)
        {
            tokens.Report(DiagnosticDescriptors.SqlCheckWithoutName, annotation.Location, subject);

            return null;
        }

        if (CheckSql.TryFrom(text, annotation.Database, out var problem) is not { } sql)
        {
            tokens.Report(
                DiagnosticDescriptors.SqlCheckOutOfParentheses,
                annotation.Location,
                problem!,
                subject
            );

            return null;
        }

        return sql;
    }

    // Null once what is wrong with the SQL of its condition is said.
    private static IndexModel? IndexOf(
        TokenStream tokens,
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        var index = Index(definition, annotation, target);

        if (annotation.Sql is not { } text)
        {
            return index;
        }

        var subject = index.IsNoOverlap ? "a 'no_overlap'" : "an index";

        return SqlOf(tokens, annotation, text, index.SqlName, subject) is { } sql
            ? index with
            {
                Sql = sql,
            }
            : null;
    }

    // Over an entity the members are those that are named, and after a member it is that one.
    private static IndexModel Index(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        return new IndexModel(
            new EquatableArray<IndexMember>([.. MembersOfIndex(annotation, target)]),
            definition.Name == AnnotationCatalog.Unique,
            annotation.Check,
            Named(annotation, "name"),
            annotation.Location
        )
        {
            AreNullsSame = annotation.AreNullsSame,
            IsNoOverlap = definition.Name == AnnotationCatalog.NoOverlap,
            IncludesEnd = annotation.IncludesEnd,
            IsAcrossTenants = annotation.IsAcrossTenants,
            IsPostgreSqlOnly = annotation.Database is not null,
            IsNamedAsRule = annotation.IsNamedAsRule,
            Method = Named(annotation, AnnotationArguments.Using),
            Include = new EquatableArray<IndexMember>([
                .. Listed(annotation, AnnotationArguments.Include),
            ]),
        };
    }

    // Those of 'per:' stand first in the index of periods (108), and no other annotation takes it.
    private static IEnumerable<IndexMember> MembersOfIndex(
        Annotation annotation,
        AnnotationTarget target
    ) =>
        target.IsEntity
            ? Listed(annotation, AnnotationArguments.Per)
                .Concat(
                    annotation
                        .Arguments.Where(x => x.Name is null)
                        .Select(x => MemberOf(annotation, x))
                )
            : [new IndexMember(target.Name, false, annotation.Location)];

    // 'name: a' and 'name: (a, b)'.
    private static IEnumerable<IndexMember> Listed(Annotation annotation, string name) =>
        annotation
            .Arguments.Where(x => x.Name == name)
            .SelectMany(x => x.Items.Count > 0 ? [.. x.Items] : new[] { x })
            .Select(x => MemberOf(annotation, x));

    private static IndexMember MemberOf(Annotation annotation, AnnotationArgument argument)
    {
        var location = argument.Location ?? annotation.Location;

        return argument.Call is { } call
                ? IndexMember.Calling(call, argument.IsDescending, location)
            : argument.Expression is { } expression
                ? IndexMember.Over(expression, argument.IsDescending, location)
            : new IndexMember(argument.Value, argument.IsDescending, location);
    }

    private static ConstraintModel Constraint(
        ConstraintKind kind,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        var positional = annotation.Arguments.Where(x => x.Name is null);

        var namesMembers =
            target.IsEntity && kind is ConstraintKind.Primary or ConstraintKind.Unique;

        var isReferenceUnique =
            target.Kind == DeclarationKind.Reference && kind == ConstraintKind.Unique;

        var arguments =
            namesMembers || isReferenceUnique
                ? []
                : positional
                    .Select(x => new ConstraintArg(
                        TextLiteral.DecodeSchema(x.Value),
                        x.Kind == TokenKind.String
                    ))
                    .ToArray();

        var targets = TargetsOf(namesMembers, isReferenceUnique, positional, target);

        return new ConstraintModel(
            kind,
            new EquatableArray<ConstraintArg>(arguments),
            targets,
            annotation.Check,
            Named(annotation, "name"),
            annotation.Location
        )
        {
            Database = annotation.Database,
            IsAcrossTenants = annotation.IsAcrossTenants,
            IsNamedAsRule = annotation.IsNamedAsRule,
            TargetLocations = namesMembers
                ? new EquatableArray<LocationInfo>([
                    .. positional.Select(x => x.Location ?? annotation.Location),
                ])
                : new EquatableArray<LocationInfo>([]),
        };
    }

    private static EquatableArray<string> TargetsOf(
        bool namesMembers,
        bool isReferenceUnique,
        IEnumerable<AnnotationArgument> positional,
        AnnotationTarget target
    ) =>
        namesMembers ? new EquatableArray<string>([.. positional.Select(x => x.Value)])
        : isReferenceUnique ? new EquatableArray<string>([target.Name])
        : new EquatableArray<string>([]);

    /// <summary>The value that <c>@default</c> takes, and the <c>=</c> of a migration.</summary>
    public static MemberDefault DefaultOf(AnnotationArgument argument, LocationInfo location) =>
        new(
            // A call is written already as GoodbQL writes it.
            argument.Call
                is null
                ? TextLiteral.DecodeSchema(argument.Value)
                : argument.Value,
            argument.Kind == TokenKind.String,
            argument.Kind == TokenKind.DoubleColon
                && argument.Call is null
                && argument.Value == MemberDefault.Clock,
            location
        )
        {
            Session = SessionNameOf(argument),
            Call = argument.Call,
        };

    private static string? SessionNameOf(AnnotationArgument argument) =>
        argument.Kind == TokenKind.DoubleColon
        && argument.Value.StartsWith(SessionExpression.Prefix, System.StringComparison.Ordinal)
            ? argument.Value.Substring(SessionExpression.Prefix.Length)
            : null;

    private static string? Named(Annotation annotation, string name) =>
        annotation.Arguments.FirstOrDefault(x => x.Name == name) is { } argument
            ? TextLiteral.DecodeSchema(argument.Value)
            : null;
}
