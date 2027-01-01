using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// What is wrong with the arguments of an annotation that stands where it may, save how many values a constraint takes.
/// </summary>
internal static class AnnotationArguments
{
    public const string Name = "name";
    public const string Converter = "converter";
    public const string Using = "using";
    public const string Include = "include";
    public const string Where = "where";

    /// <summary>The members that two rows have alike for their periods to be compared (108).</summary>
    public const string Per = "per";

    /// <summary>Whether the last day of a period belongs to it (115).</summary>
    public const string IncludesEnd = "includes_end";

    /// <summary>Whether two nulls are two values to a <c>unique</c>, as they are without it (101).</summary>
    public const string DistinctNulls = "distinct_nulls";

    /// <summary>Whether a rule is meant for the rows of every tenant, which a policy keeps apart (118).</summary>
    public const string AcrossTenants = "across_tenants";

    /// <summary>The argument of a column type that takes it outside of the table of types (079).</summary>
    public const string Force = "force";

    // Made once: a build asks for them too.
    private static readonly string[] NameOnly = [Name];
    private static readonly string[] OfCheck = [Name, CheckLanguage.Argument];
    private static readonly string[] OfPolicy =
    [
        Name,
        AnnotationCatalog.Roles,
        AnnotationCatalog.Command,
        AnnotationCatalog.Force,
    ];
    private static readonly string[] OfTable = [AnnotationCatalog.Schema];
    private static readonly string[] OfCSharp = [Converter];
    private static readonly string[] OfColumnType = [Force];
    private static readonly string[] OfUnique = [Where, DistinctNulls, AcrossTenants, Name];

    private static readonly string[] OfIndex =
    [
        Where,
        Name,
        CheckLanguage.Argument,
        Using,
        Include,
    ];

    // A 'unique' that is an index alone says what its nulls are, and whether it is meant for every tenant.
    private static readonly string[] OfUniqueIndex = [.. OfIndex, DistinctNulls, AcrossTenants];

    private static readonly string[] OfMemberIndex = [Name, Using];

    private static readonly string[] OfNoOverlap =
    [
        Per,
        Where,
        IncludesEnd,
        AcrossTenants,
        Name,
        CheckLanguage.Argument,
    ];

    /// <summary><see langword="null"/> when the arguments are those the annotation takes there.</summary>
    public static string? Fault(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    ) =>
        CommaFault(definition, annotation)
        ?? FunctionFault(definition, annotation)
        ?? ScalarFault(annotation, target)
        ?? NamedFault(definition, annotation)
        ?? PositionalFault(definition, annotation, target);

    /// <summary>The names that the arguments of the annotation may have.</summary>
    public static IReadOnlyList<string> NamedArgumentsOf(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget? target = null
    )
    {
        var isMember = target is { IsEntity: false };

        return IsIndex(definition, annotation)
                ? (
                    definition.Name == AnnotationCatalog.NoOverlap ? OfNoOverlap
                    : isMember ? OfMemberIndex
                    : definition.Name == AnnotationCatalog.Unique ? OfUniqueIndex
                    : OfIndex
                )
            : definition.Constraint == ConstraintKind.Unique ? (isMember ? NameOnly : OfUnique)
            : definition.Constraint == ConstraintKind.Check ? OfCheck
            : definition.Name == AnnotationCatalog.Policy ? OfPolicy
            : definition.Constraint is not null ? NameOnly
            : definition.Name == AnnotationCatalog.Table ? OfTable
            : definition.Name == AnnotationCatalog.ForeignKey ? NameOnly
            : definition.Name == AnnotationCatalog.CSharp ? OfCSharp
            : definition.Name == AnnotationCatalog.ColumnType ? OfColumnType
            : [];
    }

    /// <summary>
    /// Whether it declares an index (063): <c>@index</c>, a <c>no_overlap</c> (108), or a <c>@unique</c> with
    /// <c>where:</c>, with the call of a function or with <c>distinct_nulls: false</c> (101).
    /// </summary>
    public static bool IsIndex(AnnotationDefinition definition, Annotation annotation) =>
        definition.Name is AnnotationCatalog.Index or AnnotationCatalog.NoOverlap
        || (
            definition.Name == AnnotationCatalog.Unique
            && (annotation.IsConditional || annotation.HasExpression || annotation.AreNullsSame)
        );

    /// <summary>Whether a <c>@unique</c> that is a constraint takes what only an index takes (063).</summary>
    public static bool IsOfAnIndexOnAConstraint(
        AnnotationDefinition definition,
        Annotation annotation
    ) =>
        definition.Name == AnnotationCatalog.Unique
        && !IsIndex(definition, annotation)
        && annotation.Arguments.Any(x => x.Name is Using or Include);

    private static string? CommaFault(AnnotationDefinition definition, Annotation annotation) =>
        annotation.EndsInComma && definition.Name != AnnotationCatalog.ForeignKey
            ? "a ',' has an argument after it"
            : null;

    // The reader writes the clock and a value of the session as values of the kind '::'.
    private static string? FunctionFault(AnnotationDefinition definition, Annotation annotation) =>
        definition.Name != AnnotationCatalog.Default
        && annotation.Arguments.Any(x => x.Kind == TokenKind.DoubleColon)
            ? $"{annotation.Arguments.First(x => x.Kind == TokenKind.DoubleColon).Value} belongs to '@default' alone"
            : null;

    // A scalar has no 'rules', and the entities that use it are not all held by a policy (118).
    private static string? ScalarFault(Annotation annotation, AnnotationTarget target) =>
        target.Kind == DeclarationKind.Scalar && annotation.IsAcrossTenants
            ? $"'{AcrossTenants}:' is written in the 'rules' of an entity, as in 'unique(member, {AcrossTenants}: true)', and not on a scalar"
            : null;

    // '@when_deleted' (ORM595), '@foreign_key' (ORM625) and '@checked_at' (ORM684) report any invalid shape of their
    // arguments in DeclarationAnnotations.
    private static bool ReadsItsOwnArguments(AnnotationDefinition definition) =>
        definition.Name
            is AnnotationCatalog.WhenDeleted
                or AnnotationCatalog.ForeignKey
                or AnnotationCatalog.CheckedAt;

    private static string? NamedFault(AnnotationDefinition definition, Annotation annotation)
    {
        var accepted = NamedArgumentsOf(definition, annotation);

        if (ReadsItsOwnArguments(definition))
        {
            return null;
        }

        var seen = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var argument in annotation.Arguments)
        {
            if (argument.Name is null)
            {
                if (seen.Count > 0)
                {
                    return "a positional argument comes before the named ones";
                }

                continue;
            }

            if (!accepted.Contains(argument.Name))
            {
                return $"there is no argument '{argument.Name}:'";
            }

            if (!seen.Add(argument.Name))
            {
                return $"'{argument.Name}:' is written twice";
            }

            if (argument.Name is Include or Per)
            {
                if (argument.Kind != TokenKind.Identifier && argument.Items.Count == 0)
                {
                    return $"'{argument.Name}:' takes a member, or members in parentheses";
                }

                continue;
            }

            if (
                argument.Name == CheckLanguage.Argument
                && IsIndex(definition, annotation)
                && !annotation.IsConditional
            )
            {
                return "'language:' says what 'where:' is written in, and there is no 'where:'";
            }

            // What 'language:' takes is judged where the condition is read, and 'to:', 'for:' and 'force:' by the rules
            // of policies (ORM520, ORM535, ORM583).
            if (
                IsJudgedByPolicies(definition, argument.Name)
                || IsLanguageOfCheck(definition, argument.Name)
            )
            {
                continue;
            }

            if (argument.Name is Force or DistinctNulls or IncludesEnd)
            {
                if (
                    argument.Kind != TokenKind.Identifier
                    || argument.Value is not ("true" or "false")
                )
                {
                    return $"'{argument.Name}:' takes true or false";
                }

                continue;
            }

            if (argument.Name == AcrossTenants)
            {
                if (argument is not { Kind: TokenKind.Identifier, Value: "true" })
                {
                    return $"'{AcrossTenants}:' takes true alone; leave it out of a rule that is not meant for all tenants";
                }

                continue;
            }

            // An empty converter is no C# name, which is said as that (ORM395).
            if (
                argument.Kind != TokenKind.String
                || (argument.Value.Length == 0 && argument.Name != Converter)
            )
            {
                return $"'{argument.Name}:' takes a text, as in {argument.Name}: \"…\"";
            }
        }

        return null;
    }

    private static bool IsJudgedByPolicies(AnnotationDefinition definition, string argument) =>
        definition.Name == AnnotationCatalog.Policy
        && argument
            is AnnotationCatalog.Roles
                or AnnotationCatalog.Command
                or AnnotationCatalog.Force;

    private static bool IsLanguageOfCheck(AnnotationDefinition definition, string argument) =>
        (
            definition.Constraint == ConstraintKind.Check
            || AnnotationCatalog.ReadsAsAnIndex(definition.Name)
        )
        && argument == CheckLanguage.Argument;

    private static string? PositionalFault(
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        var positional = annotation.Arguments.Where(x => x.Name is null).ToList();

        if (definition.Name == AnnotationCatalog.NoOverlap)
        {
            return positional.Count == 2 && positional.All(x => x.Kind == TokenKind.Identifier)
                ? null
                : "it takes the start and the end of a period, which are two members, as in "
                    + "'postgres::no_overlap(starts, ends, per: room)'";
        }

        if (definition.Name == AnnotationCatalog.Index)
        {
            return positional.All(x => x.Kind == TokenKind.Identifier)
                ? null
                : "members are named by their identifiers, not by texts";
        }

        // Over an entity, `@primary` and `@unique` take the names of members.
        if (
            target.IsEntity
            && definition.Constraint is ConstraintKind.Primary or ConstraintKind.Unique
        )
        {
            return positional.All(x => x.Kind == TokenKind.Identifier)
                ? null
                : "members are named by their identifiers, not by texts";
        }

        if (definition.Name == AnnotationCatalog.Policy)
        {
            return annotation.Check is null || positional.Count > 0
                ? "it takes a condition, as in 'policy(member == session.name)'"
                : null;
        }

        // How many values a constraint takes, and of what form, is for the schema validator to say (ORM118).
        if (definition.Constraint is not null)
        {
            return null;
        }

        if (ReadsItsOwnArguments(definition))
        {
            return null;
        }

        if (
            definition.Name
            is AnnotationCatalog.Generated
                or AnnotationCatalog.Materialized
                or AnnotationCatalog.Pure
        )
        {
            return annotation.Arguments.Count == 0 ? null : "it takes no argument";
        }

        if (definition.Name == AnnotationCatalog.Stored)
        {
            return StoredFault(annotation, target);
        }

        // Whether the value is one of the member is for the schema validator to say.
        if (definition.Name == AnnotationCatalog.Default)
        {
            return positional.Count == 1 ? null : "it takes one value";
        }

        if (positional.Count > 1 || (definition.IsArgumentRequired && positional.Count == 0))
        {
            return definition.IsArgumentRequired
                ? "it takes one argument"
                : "it takes one argument at most";
        }

        if (definition.Name == AnnotationCatalog.Setting)
        {
            return positional[0].Kind == TokenKind.String
                ? null
                : "it takes the name of a setting in quotes";
        }

        if (
            definition.Name == AnnotationCatalog.ColumnType
            && positional.Any(x => x.Kind != TokenKind.String)
        )
        {
            return "a type is a text";
        }

        // Whether the text is a C# name is judged when it is read (ORM395).
        if (definition.Name == AnnotationCatalog.CSharp)
        {
            return positional.All(x => x.Kind == TokenKind.String) ? null : "a C# type is a text";
        }

        // '@column', '@schema' and '@table' take database names.
        if (positional.Any(x => x.Kind != TokenKind.String))
        {
            return "a database name is a text";
        }

        if (
            definition.Name != AnnotationCatalog.ColumnType
            && positional.Any(x => x.Value.Length == 0)
        )
        {
            return "a database name cannot be empty";
        }

        return definition.Name == AnnotationCatalog.Table && annotation.Arguments.Count == 0
            ? "it takes a table, a 'schema:' or both"
            : null;
    }

    private static string? StoredFault(Annotation annotation, AnnotationTarget target) =>
        target.Kind == DeclarationKind.ComputedMember
            ? annotation.Arguments.Count == 0
                ? null
                : "it takes no argument: the body is what the database keeps"
            : annotation.Arguments is [{ Expression: not null }]
                ? null
                : "a migration writes what is kept, as in '@stored(paid_at ?? created_at)'";
}
