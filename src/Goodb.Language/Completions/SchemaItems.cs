using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What may be written in the declarations of the schema, types aside.</summary>
internal static class SchemaItems
{
    public static IEnumerable<Completion> Annotations(ExpectedAnnotation expected)
    {
        // Where no declaration follows yet, an annotation may be of an entity, of a view or of a member.
        var targets = expected.Target is { } known
            ? [known]
            : new[]
            {
                new AnnotationTarget(DeclarationKind.Entity, "entity"),
                new AnnotationTarget(DeclarationKind.View, "view"),
                new AnnotationTarget(DeclarationKind.Function, "function"),
                new AnnotationTarget(DeclarationKind.Member, "member"),
            };

        foreach (var definition in AnnotationCatalog.Definitions)
        {
            var target = targets.FirstOrDefault(x =>
                DeclarationAnnotations.Offers(definition, x, expected.Written)
                && AcceptsValueOf(definition, x)
            );

            if (target is null)
            {
                continue;
            }

            var needs = DeclarationAnnotations.NeedsArguments(definition, target);

            foreach (var name in NamesOf(definition, expected.Database))
            {
                yield return new Completion(
                    name,
                    expected.IsRule ? CompletionKind.Keyword : CompletionKind.Annotation
                )
                {
                    Detail = expected.IsRule ? name : "@" + name,
                    Rank = needs ? CompletionRank.Possible : CompletionRank.Likely,
                    Snippet = needs ? name + "($0)" : null,
                };
            }
        }
    }

    public static IEnumerable<Completion> PolicyCommands() =>
        PolicyCommandWords.All.Select(x => new Completion(
            PolicyCommandWords.WordOf(x),
            CompletionKind.Option
        )
        {
            Written = $"\"{PolicyCommandWords.WordOf(x)}\"",
        });

    public static IEnumerable<Completion> PolicyForce() =>
        [new Completion("true", CompletionKind.Option)];

    public static IEnumerable<Completion> ColumnTypeForce() =>
        [
            new Completion("true", CompletionKind.Option),
            new Completion("false", CompletionKind.Option),
        ];

    public static IEnumerable<Completion> WhenDeleted() =>
        DeleteRuleWords.All.Select(x => new Completion(x, CompletionKind.Option));

    public static IEnumerable<Completion> CheckLanguages(ExpectedCheckLanguage expected) =>
        Quoted(expected.AllowsSql ? [CheckLanguage.Goql, CheckLanguage.Sql] : [CheckLanguage.Goql]);

    public static IEnumerable<Completion> IndexAccessMethods() => Quoted(IndexAccessMethod.All);

    private static IEnumerable<Completion> Quoted(IEnumerable<string> options) =>
        options.Select(x => new Completion(x, CompletionKind.Option) { Written = $"\"{x}\"" });

    // How it may be written: after 'database::' only by those that are written for that database, and otherwise both
    // ways by those that take a database without requiring it.
    private static IEnumerable<string> NamesOf(AnnotationDefinition definition, string? database)
    {
        if (database is not null)
        {
            return DatabaseName.Named(database) is { } named && definition.Databases.Contains(named)
                ? [definition.Name]
                : [];
        }

        var prefixed = definition.Databases.Select(x => $"{x.Value}::{definition.Name}");

        return definition.RequiresDatabase ? prefixed : prefixed.Prepend(definition.Name);
    }

    // As the validator judges the type of what is annotated.
    private static bool AcceptsValueOf(AnnotationDefinition definition, AnnotationTarget target) =>
        definition.Constraint is not { } constraint
        || target.ValueType is not { } type
        || SchemaValidator.AppliesTo(constraint, GoodbType.From(type));

    public static IEnumerable<Completion> Bases(ExpectedBase expected, CompletionSubject subject)
    {
        var bases = expected.Module is { } module
            ? subject
                .Entities.Templates.Where(x => x.Module == module)
                .Select(x => x.Model.Name)
                .Where(x => !expected.Written.Contains($"{module}.{x}"))
            : expected.Bases.Union(BasesOfOtherFiles(subject));

        return bases
            .Except(expected.Written)
            .Select(x => new Completion(x, CompletionKind.Trait) { Detail = "base" });
    }

    // The name alone means what its module declares, and else the only one of the project (049).
    private static IEnumerable<string> BasesOfOtherFiles(CompletionSubject subject)
    {
        var types = TypeItems.TypesOf(subject);

        var own = new HashSet<string>(
            subject
                .Files.Where(x => x.ModuleName == subject.Module)
                .SelectMany(x => x.Named)
                .Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        return subject
            .Entities.Templates.Where(x =>
                x.Model.NameLocation?.FilePath != subject.Path
                && (x.Module == subject.Module || !own.Contains(x.Model.Name))
                && !types.Meant(x.Model.Name, subject.Module).IsAmbiguous
            )
            .Select(x => x.Model.Name);
    }

    public static IEnumerable<Completion> Options(
        ExpectedOption expected,
        CompletionSubject subject
    ) =>
        OptionNames(expected, subject)
            .Select(x => new Completion(x, CompletionKind.Option) { Written = x + ": " });

    // A collection of values takes none until 'from:' or 'value:' says that an entity holds them (047), or 'table:' that
    // it has a table of its own (048), which a collection of a record takes too.
    private static IEnumerable<string> OptionNames(
        ExpectedOption expected,
        CompletionSubject subject
    )
    {
        if (expected.Written.Contains(CollectionTableOptions.Table))
        {
            return CollectionTableOptions.NamesOf(expected.Kind).Except(expected.Written);
        }

        // A 'Bag' has no table.
        string[] table = expected.Kind == ReferenceKind.Bag ? [] : [CollectionTableOptions.Table];

        return expected.Values switch
        {
            null when expected.Element is { } element && subject.IsRecordOfModule(element) => table,
            null => CollectionOptions.NamesOf(expected.Kind),
            { IsFromEntity: false } => [CollectionOptions.From, CollectionOptions.Value, .. table],
            _ => CollectionOptions.NamesOfRead(expected.Kind),
        };
    }

    // As the element of a collection of entities, which an entity of the file is.
    public static IEnumerable<Completion> ReadSources(CompletionSubject subject) =>
        subject
            .Entities.VisibleFrom(subject.Module)
            .Where(x => x.Model.NameLocation?.FilePath == subject.Path)
            .Select(x => TypeItems.Of(x, subject));

    public static IEnumerable<Completion> ReadValueMembers(
        ExpectedReadValue expected,
        CompletionSubject subject
    )
    {
        if (subject.Entities.Referred(subject.Module, expected.Entity) is not { } declared)
        {
            return [];
        }

        var entity = declared.SeenFrom(string.Empty);

        return MemberItems
            .Properties(entity, subject)
            .Where(item =>
                entity.Model.Properties.Any(x =>
                    x.Name == item.Label && CollectionRules.CanBeValue(x, expected.Type)
                )
            );
    }

    public static IEnumerable<Completion> MemberNames(
        ExpectedMemberName expected,
        CompletionSubject subject
    )
    {
        var argumentNames = expected.ArgumentNames.Select(x => new Completion(
            x,
            CompletionKind.Option
        )
        {
            Written = x + ": ",
        });

        // Nothing but a duration stands there (126), which is offered with the functions of the check.
        if (MovedInstant.Is(expected.AddedTo, expected.Entity, scalarType: null, subject))
        {
            return [];
        }

        if (expected.IsDefaultValue)
        {
            return DefaultValues(expected, subject);
        }

        if (
            expected.IsNamed
            || subject.Entities.Referred(subject.Module, expected.Entity) is not { } declared
        )
        {
            return argumentNames;
        }

        var entity = declared.SeenFrom(string.Empty);

        if (expected.IsOfCall)
        {
            return MemberItems.SingleValueProperties(entity, subject);
        }

        var properties =
            expected.IsInCondition || expected.IsOfKey
                ? MemberItems.SingleValueProperties(entity, subject)
                : MemberItems.Properties(entity, subject);

        var references = expected.IsInCondition
            ? MemberItems.SingleColumnReferences(entity, subject)
            : MemberItems.ToOneReferences(entity, subject);

        var brought = MembersWithoutANewColumn(expected, entity, subject);

        return properties
            .Concat(references)
            .Concat(
                expected.IsOfKey || expected.IsOfIndex
                    ? PartItems.OfSharedReferences(entity, subject)
                : expected.ReadsParts ? PartItems.OfReferences(entity, subject)
                : []
            )
            // An index is over them as it is over a call, and 'include:' keeps columns alone.
            .Concat(
                expected.TakesCall ? MemberItems.Computed(entity, subject)
                : expected.IsIncluded ? MemberItems.Kept(entity, subject)
                : []
            )
            .Where(x => !IsWritten(x.Label, expected) && !brought.Contains(x.Label))
            .Where(x => ArgumentFit.InACheck(expected.ArgumentType, x))
            .Concat(
                expected.TakesCall
                    ? FunctionItems
                        .FunctionsOfAValue(subject)
                        .Concat(FunctionItems.OfTheLanguage(subject, x => x.MayBeIndexKey))
                    : []
            )
            .Concat(argumentNames);
    }

    // The columns of a part are among those of the reference that is written.
    private static bool IsWritten(string member, ExpectedMemberName expected) =>
        expected.Written.Contains(member)
        || PartName.PartOf(member) is not null
            && expected.WrittenBefore.Contains(PartName.MemberOf(member));

    // As IndexRules judges them: a reference that shares brings the column of another member too (040, 063).
    private static HashSet<string> MembersWithoutANewColumn(
        ExpectedMemberName expected,
        CatalogEntity entity,
        CompletionSubject subject
    )
    {
        if (expected.Brought.Count == 0)
        {
            return [];
        }

        var naming = subject.Catalog.Naming;

        var columns = EntityColumns.ColumnsByMember(
            entity.Model,
            x => subject.Catalog.ColumnsOf(entity, x, naming),
            naming
        );

        var held = new HashSet<string>(
            expected.Brought.SelectMany(x => columns.TryGetValue(x, out var found) ? found : []),
            System.StringComparer.Ordinal
        );

        return new HashSet<string>(
            columns.Where(x => x.Value.Count > 0 && x.Value.All(held.Contains)).Select(x => x.Key),
            System.StringComparer.Ordinal
        );
    }

    private static IEnumerable<Completion> DefaultValues(
        ExpectedMemberName expected,
        CompletionSubject subject
    )
    {
        var values = SessionItems
            .Of(
                new ExpectedSessionValue(IsAfterPrefix: false)
                {
                    TargetType = expected.DefaultValueType,
                },
                subject
            )
            .Concat(FunctionItems.FunctionsForDefault(expected, subject));

        return expected.DefaultValueType is not { } type || FilledMemberRules.TakesTheClock(type)
            ? values.Concat(FunctionItems.OfTheLanguage(subject, x => x == LanguageFunctions.Now))
            : values;
    }
}
