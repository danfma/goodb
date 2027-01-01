using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The types that may be written where the name of one stands.</summary>
internal static class TypeItems
{
    public static IEnumerable<Completion> At(ExpectedType expected, CompletionSubject subject)
    {
        var place = ResolvedPlace(expected, subject);
        var taken = AcceptedTypes.At(place);
        var accepted = taken.Values;

        var values = accepted.Select(x => new Completion(x, CompletionKind.ValueType)
        {
            Detail = "value type",
        });

        var declared =
            taken.TakesScalars ? ScalarsAt(expected, place, subject)
            : taken.TakesScalarsOfUnits ? subject.ScalarsOfUnits()
            : [];

        // A unit looks for an entity among the entities alone; a schema among every type.
        var index = expected.Place is TypePlace.Parameter or TypePlace.FunctionParameter
            ? new DeclarationIndex([])
            : TypesOf(subject);

        var scalars = declared
            .Where(x => !index.Meant(x, subject.Module).IsAmbiguous)
            .Select(x => Named(x, CompletionKind.Scalar, "scalar", subject));

        var aliases = subject
            .Names.Aliases.Where(x =>
                x.Type is not null && Takes(place, x, expected, accepted, declared, subject)
            )
            .Select(x => Named(x.Name, CompletionKind.Alias, "alias", subject));

        var entities =
            taken.TakesEntities && !expected.HasTable
                ? subject
                    .Entities.VisibleFrom(subject.Module)
                    .Concat(place == TypePlace.Extension ? TemplatesOf(subject) : [])
                    .Where(x =>
                        MayType(place, x, expected.Member, expected.NamesItsKey, subject)
                        && IsMeant(x, index, subject)
                    )
                    .Select(x => Of(x, subject))
                : [];

        var collections = taken.TakesCollections ? CollectionSyntax.Words.Select(CollectionOf) : [];

        return values
            .Concat(scalars)
            .Concat(aliases)
            .Concat(RecordsAt(expected, subject))
            .Concat(entities)
            .Concat(collections);
    }

    /// <summary>
    /// The kinds of declared types that may stand at <paramref name="expected"/>, even when every unqualified candidate
    /// is ambiguous.
    /// </summary>
    internal static IEnumerable<CompletionKind> AcceptedKinds(
        ExpectedType expected,
        CompletionSubject subject
    )
    {
        var taken = AcceptedTypes.At(ResolvedPlace(expected, subject));

        if (taken.TakesEntities && !expected.HasTable)
        {
            yield return CompletionKind.Entity;
        }

        if (taken.TakesScalars || taken.TakesScalarsOfUnits)
        {
            yield return CompletionKind.Scalar;
        }

        if (TakesRecords(expected))
        {
            yield return CompletionKind.Record;
        }
    }

    // A map of entities is keyed by whatever the member that keys it is.
    private static TypePlace ResolvedPlace(ExpectedType expected, CompletionSubject subject) =>
        expected.Place is TypePlace.MemberKey or TypePlace.AliasKey
        && expected.Element is { } element
        && subject.Entities.Meant(element, subject.Module) is { } entity
        && IsMeant(entity, TypesOf(subject), subject)
            ? TypePlace.EntityMapKey
            : expected.Place;

    // Whether the name alone means the entity, and no other type that has it.
    private static bool IsMeant(
        ProjectEntity entity,
        DeclarationIndex index,
        CompletionSubject subject
    ) =>
        index.Meant(entity.Model.Name, subject.Module) is { IsAmbiguous: false, Module: var module }
        && (module is null || module == entity.Module);

    private static bool TakesRecords(ExpectedType expected) =>
        expected.TakesRecord
        || !expected.RefusesRecord
            && expected.Place
                is TypePlace.Parameter
                    or TypePlace.ListElement
                    or TypePlace.ParameterElement;

    // A unit takes a 'record' as a parameter (048), and a collection with a table of its own holds one: of its module,
    // or of another where the name alone means it.
    private static IEnumerable<Completion> RecordsAt(
        ExpectedType expected,
        CompletionSubject subject
    )
    {
        if (!TakesRecords(expected))
        {
            return [];
        }

        var index = TypesOf(subject);

        return subject
            .Files.SelectMany(
                x => x.Named.Where(n => n.Kind == DeclaredName.Record),
                (file, declared) => (file.ModuleName, declared.Name)
            )
            .Where(x =>
                expected.TakesRecord
                    ? x.ModuleName == subject.Module && IsHeldByATable(x.Name, subject)
                    : index.Meant(x.Name, subject.Module).Module == x.ModuleName
            )
            .Select(x => Named(x.Name, CompletionKind.Record, "record", subject));
    }

    // A collection with a table holds no record that holds a key.
    private static bool IsHeldByATable(string name, CompletionSubject subject) =>
        subject.Entities.Record(subject.Module, name) is not { Model.References.Count: > 0 };

    public static DeclarationIndex TypesOf(CompletionSubject subject) =>
        new(
            subject.Files.SelectMany(
                x =>
                    x.Named.Where(n => n.Kind != DeclaredName.Function)
                        .Select(n => n.Name)
                        .Concat(x.Aliases.Select(a => a.Name)),
                (file, name) => (file.ModuleName, name)
            )
        );

    private static IEnumerable<ProjectEntity> TemplatesOf(CompletionSubject subject) =>
        subject.Entities.Templates.Where(x => x.Module == subject.Module);

    public static Completion Of(ProjectEntity entity, CompletionSubject subject) =>
        new(entity.Model.Name, CompletionKind.Entity)
        {
            Detail = $"entity {entity.Module}.{entity.Model.Name}",
            Documentation = subject.CommentOf(entity.Model.NameLocation),
            Rank =
                entity.Module == subject.Module ? CompletionRank.Likely : CompletionRank.Possible,
        };

    private static Completion Named(
        string name,
        CompletionKind kind,
        string detail,
        CompletionSubject subject
    ) =>
        new(name, kind)
        {
            Detail = detail,
            Documentation = subject.CommentOf(subject.DeclarationOf(name)),
        };

    // An alias may name a scalar of any file of its module. Elsewhere the file names its own, and only those that the
    // place holds.
    private static IReadOnlyList<string> ScalarsAt(
        ExpectedType expected,
        TypePlace held,
        CompletionSubject subject
    ) =>
        expected.Place switch
        {
            TypePlace.AliasType or TypePlace.AliasElement or TypePlace.AliasKey =>
                subject.ScalarsOfModule(),
            TypePlace.Extension => subject.ScalarsOfModule(),
            // As the validator, which takes a scalar of any file of the module over a type that a session holds.
            TypePlace.SessionValue => subject.ScalarsOfModule(AcceptedTypes.At(held).Values),
            _ => [.. expected.Scalars.Where(x => Holds(held, x)).Select(x => x.Name)],
        };

    private static bool Holds(TypePlace place, ScalarTypeModel scalar) =>
        place switch
        {
            TypePlace.MemberElement or TypePlace.MemberKey => ValueCollectionDeclaration.RefusalOf(
                scalar,
                scalar.BaseDslType,
                place
            )
                is null,
            TypePlace.EntityMapKey => CollectionRules.CanBeKey(scalar.BaseDslType),
            _ => true,
        };

    // A view has no table to refer to, and no key (099). A member refers to an entity of any file (049). A parameter or record member holds a key of any entity with a
    // primary key, or an unconditional unique when 'by (…)' follows (040, 086).
    internal static bool MayType(
        TypePlace place,
        ProjectEntity entity,
        WrittenMember? member,
        bool namesItsKey,
        CompletionSubject subject
    ) =>
        (place == TypePlace.Extension || !entity.Model.IsView)
        && place switch
        {
            // A record holds an entity key: primary, or one that 'by (…)' names (049, 055, 086).
            TypePlace.Member when member is not null && subject.IsRecordOfFile(member.Entity) =>
                EntityColumns.KeyMemberNames(entity.Model).Count > 0
                    || (namesItsKey || member.NamesItsKey)
                        && UniqueKeys.UniquesOf(entity.Model).Any(),
            // A reference takes no '@primary': the rule 'primary(…)' names it.
            TypePlace.Member when member is { IsKey: true } => false,
            // What is held by one member refers to a key: the primary one, or one that 'by (…)' names (086).
            TypePlace.Member => (
                EntityColumns.KeyMemberNames(entity.Model).Count > 0
                || (namesItsKey || member is { NamesItsKey: true })
                    && UniqueKeys.UniquesOf(entity.Model).Any()
            ) && !ClosesACircle(member, entity, subject),
            TypePlace.Parameter => EntityColumns.KeyMemberNames(entity.Model).Count > 0
                || namesItsKey && UniqueKeys.UniquesOf(entity.Model).Any(),
            _ => true,
        };

    // A member of a key whose entity leads back to it through keys is refused (040).
    private static bool ClosesACircle(
        WrittenMember? member,
        ProjectEntity target,
        CompletionSubject subject
    )
    {
        if (
            member is null
            || subject.Entities.Referred(subject.Module, member.Entity) is not { } declared
        )
        {
            return false;
        }

        var owner = declared.SeenFrom(string.Empty);

        if (!EntityColumns.KeyMemberNames(owner.Model).Contains(member.Name))
        {
            return false;
        }

        var referring = HypotheticalReference.Added(
            owner,
            member.Name,
            target.Model.Name,
            keyParts: []
        );

        var key = KeyColumns.Of(
            referring,
            x => x.Model,
            (from, reference) => referring.Reached(subject.Catalog, from, reference),
            subject.Entities.Settings.Naming
        );

        return key.Problem == KeyProblem.Cycle;
    }

    private static bool Takes(
        TypePlace place,
        ModuleAlias alias,
        ExpectedType expected,
        IEnumerable<string> accepted,
        IReadOnlyList<string> scalars,
        CompletionSubject subject
    )
    {
        var taken = AcceptedTypes.At(place);

        if (alias.Type!.IsCollection)
        {
            return taken.TakesCollections && IsCollectionOf(place, alias.Type, subject);
        }

        if (alias.IsEntity)
        {
            return taken.TakesEntities
                && subject.Entities.Meant(alias.Type.Name, subject.Module) is { } named
                && MayType(place, named, expected.Member, expected.NamesItsKey, subject);
        }

        return accepted.Contains(alias.Type.Name) || scalars.Contains(alias.Type.Name);
    }

    // A parameter is a collection of values only, but for a list of a query, which 'in' reads.
    private static bool IsCollectionOf(
        TypePlace place,
        TypeReference written,
        CompletionSubject subject
    ) =>
        place switch
        {
            TypePlace.Parameter when written.Kind == ReferenceKind.List => AcceptedTypes
                .At(TypePlace.ListElement)
                .Values.Concat(subject.ScalarsOfUnits())
                .Contains(written.Name),
            TypePlace.Parameter or TypePlace.FunctionParameter => ValueCollectionType.Of(written)
                is not null,
            _ => true,
        };

    private static Completion CollectionOf(string name) =>
        new(name, CompletionKind.Collection)
        {
            Detail = "collection",
            Snippet = name == nameof(ReferenceKind.Map) ? "Map<$1, $2>" : name + "<$1>",
        };
}
