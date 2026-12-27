using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;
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
        var declared = new DeclaredAnnotations(constraints) { Policies = policies };
        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        if (tokens.Asked is not null)
        {
            ExpectAt(tokens, annotations, target);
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

            if (definition.Constraint is { } kind)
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

        return new DeclaredColumnType(type, annotation.Location);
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
    /// Whether an annotation may be written over <paramref name="target"/> beside those that it has.
    /// </summary>
    public static bool Offers(
        AnnotationDefinition definition,
        AnnotationTarget target,
        IReadOnlyCollection<string> written
    ) =>
        !(IsOfOneValue(definition) && target.Kind == DeclarationKind.ValueCollection)
        && AnnotationPlacement.Refusal(definition, Unwritten(definition, target), target) is null
        && (MayRepeat(definition, target) || !written.Contains(definition.Name));

    /// <summary>Whether the annotation says nothing without arguments where it stands.</summary>
    public static bool NeedsArguments(AnnotationDefinition definition, AnnotationTarget target) =>
        (target.IsEntity && definition.Constraint is not null)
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

    /// <summary>What is expected between the parentheses of <paramref name="annotation"/>.</summary>
    public static Expectation ArgumentOf(Annotation annotation, string entity)
    {
        if (annotation.Arguments is [.., { Kind: TokenKind.Cursor }])
        {
            return new ExpectedPolicyCommand();
        }

        var definition = AnnotationCatalog.Find(annotation.Name);
        var written = annotation.Arguments.Where(x => x.Name is not null).ToList();
        var isInCondition = annotation.Cursor == AnnotationCursor.Condition;

        return new ExpectedMemberName(entity)
        {
            // The condition stands before them.
            ArgumentNames =
                definition is null || isInCondition
                    ? []
                    :
                    [
                        .. AnnotationArguments
                            .NamedArgumentsOf(definition)
                            .Where(x => written.All(a => a.Name != x))
                            // It needs 'to:', so it is offered once that is written (069).
                            .Where(x =>
                                x != AnnotationCatalog.Command
                                || written.Any(a => a.Name == AnnotationCatalog.Roles)
                            ),
                    ],
            // None without a name comes after one that has it, or after a condition.
            IsNamed = !isInCondition && (written.Count > 0 || definition?.HasCondition == true),
            IsDefaultValue = definition?.CallsFunctions == true,
        };
    }

    // What is asked of the annotations is answered by what they annotate.
    private static void ExpectAt(
        TokenStream tokens,
        IReadOnlyList<Annotation> annotations,
        AnnotationTarget target
    )
    {
        var asked = annotations.FirstOrDefault(x => x.Cursor != AnnotationCursor.None);

        if (asked is null)
        {
            return;
        }

        tokens.Asked?.Takes(
            asked.Cursor is AnnotationCursor.Argument or AnnotationCursor.Condition
                ? ArgumentOf(asked, target.Entity ?? target.Name)
                : new ExpectedAnnotation(
                    target,
                    [.. annotations.Where(x => x != asked).Select(x => x.Name)],
                    asked.DatabaseWritten
                )
        );
    }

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
        if (RemovedAnnotationNames.Is(annotation.Name))
        {
            RemovedAnnotationNames.Refuse(tokens, annotation);

            return null;
        }

        if (AnnotationCatalog.Find(annotation.Name) is not { } definition)
        {
            tokens.Report(
                DiagnosticDescriptors.UnknownAnnotation,
                annotation.Location,
                annotation.Name,
                AnnotationCatalog.ClosestTo(annotation.Name)
            );

            return null;
        }

        if (IsOfOneValue(definition) && target.Kind == DeclarationKind.ValueCollection)
        {
            tokens.Report(
                DiagnosticDescriptors.ConstraintOfOneValue,
                annotation.Location,
                $"'@{definition.Name}'",
                target.Name
            );

            return null;
        }

        if (AnnotationPlacement.Refusal(definition, annotation, target) is { } refusal)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                refusal
            );

            return null;
        }

        if (!MayRepeat(definition, target) && !seen.Add(definition.Name))
        {
            tokens.Report(
                DiagnosticDescriptors.RepeatedAnnotation,
                annotation.Location,
                definition.Name,
                target.Name
            );

            return null;
        }

        // What is wrong with it is said; its arguments are not all there to be judged.
        if (annotation.IsMalformed)
        {
            return null;
        }

        if (AnnotationArguments.Fault(definition, annotation, target) is { } fault)
        {
            tokens.Report(
                DiagnosticDescriptors.WrongAnnotationArguments,
                annotation.Location,
                definition.Name,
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
                "'to:' names a role of PostgreSQL: write '@postgres::policy(…, to: \"…\")'"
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

    private static bool IsOfOneValue(AnnotationDefinition definition) =>
        definition.Constraint is not null
        || definition.Name is AnnotationCatalog.Generated or AnnotationCatalog.Default;

    private static bool MayRepeat(AnnotationDefinition definition, AnnotationTarget target) =>
        definition.Constraint == ConstraintKind.Check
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

        if (constraint.SqlName is null)
        {
            tokens.Report(DiagnosticDescriptors.SqlCheckWithoutName, annotation.Location);

            return null;
        }

        if (CheckSql.TryFrom(text, annotation.Database, out var problem) is not { } sql)
        {
            tokens.Report(
                DiagnosticDescriptors.SqlCheckOutOfParentheses,
                annotation.Location,
                problem!
            );

            return null;
        }

        return constraint with
        {
            Sql = sql,
        };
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

        var arguments = namesMembers
            ? []
            : positional
                .Select(x => new ConstraintArg(
                    TextLiteral.DecodeSchema(x.Value),
                    x.Kind == TokenKind.String
                ))
                .ToArray();

        return new ConstraintModel(
            kind,
            new EquatableArray<ConstraintArg>(arguments),
            new EquatableArray<string>(namesMembers ? [.. positional.Select(x => x.Value)] : []),
            annotation.Check,
            Named(annotation, "name"),
            annotation.Location
        )
        {
            Database = annotation.Database,
        };
    }

    /// <summary>The value that <c>@default</c> takes, and the <c>=</c> of a migration.</summary>
    public static MemberDefault DefaultOf(AnnotationArgument argument, LocationInfo location) =>
        new(
            // A call is written already as GoodbQL writes it.
            argument.Call
                is null
                ? TextLiteral.DecodeSchema(argument.Value)
                : argument.Value,
            argument.Kind == TokenKind.String,
            argument.Kind == TokenKind.DoubleColon && argument.Value == NativeFunction.Now.Call,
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
