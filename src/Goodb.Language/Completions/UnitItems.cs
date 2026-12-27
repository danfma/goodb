using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What may be written in the body of a query or of a mutation.</summary>
internal static class UnitItems
{
    public static IEnumerable<Completion> Words(IEnumerable<string> words) =>
        words.Select(x => new Completion(x, CompletionKind.Keyword) { Rank = CompletionRank.Word });

    // A project of SQLite alone is refused every row lock (ORM494).
    public static IEnumerable<Completion> RowLock(
        ExpectedRowLock expected,
        CompletionSubject subject
    ) => subject.Entities.Settings.RunsOnSqliteAlone ? [] : Words(expected.Words);

    // The side of a 'left join' that may have no row is not locked (ORM493).
    public static IEnumerable<Completion> LockedRows(ExpectedLockedRow expected) =>
        expected
            .Scope.Names.Where(x =>
                x is { Origin: NameOrigin.Row, MayHaveNoRow: false }
                && !expected.Written.Contains(x.Text)
            )
            .Select(NameOf);

    public static IEnumerable<Completion> Values(ExpectedValue expected, CompletionSubject subject)
    {
        var scope = expected.Scope;
        var names = scope.Names.Select(NameOf);

        var parameters = scope.Parameters.Select(x => new Completion(
            x.Name,
            CompletionKind.Parameter
        )
        {
            Detail = x.IsList ? $"List<{x.DslType}>" : x.DslType,
            Rank = CompletionRank.Likely,
        });

        var bindings = scope.Bindings.Select(x => new Completion(x, CompletionKind.Binding)
        {
            Detail = "with",
        });

        if (expected.IsParameterOnly)
        {
            return parameters;
        }

        var functions = !expected.IsNameOnly
            ? FunctionItems
                .Functions(subject.Module, subject)
                .Concat(FunctionItems.QualifiedFunctions(subject))
                .Append(FunctionItems.LibraryCall())
                .Concat(SessionItems.Of(new ExpectedSessionValue(IsAfterPrefix: false), subject))
            : [];

        var words = expected.OpensQuery
            ? new[] { new Completion("from", CompletionKind.Keyword) }
            : [];

        return names.Concat(parameters).Concat(bindings).Concat(functions).Concat(words);
    }

    public static IEnumerable<Completion> Sources(
        ExpectedSource expected,
        CompletionSubject subject
    )
    {
        var entities = subject
            .Entities.VisibleFrom(subject.Module)
            .Select(x => TypeItems.Of(x, subject));

        var aliases = subject
            .Names.Aliases.Where(x => x.IsEntity)
            .Select(x => new Completion(x.Name, CompletionKind.Alias)
            {
                Detail = "alias = " + x.Type!.Name,
            });

        return entities
            .Concat(aliases)
            .Concat(expected.IsNested ? CollectionsOfRows(expected.Scope, subject) : []);
    }

    public static IEnumerable<Completion> ShapeMembers(
        ExpectedShapeMember expected,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);
        // The shape of an item starts at what the item is, and that of a row at its alias.
        var entity = expected.Item is { } item
            ? (types.Of(item) as ReceiverType.OfRow)?.Entity
            : types.RowOf(expected.Path[0]);

        var isOfElements = expected.IsOfElements;

        foreach (var member in expected.Path.Skip(expected.Item is null ? 1 : 0))
        {
            var reached = entity is null
                ? null
                : types.MemberOf(new ReceiverType.OfRow(entity), member);

            isOfElements |= reached is ReceiverType.OfRows;
            entity = reached switch
            {
                ReceiverType.OfRow row => row.Entity,
                ReceiverType.OfRows rows => rows.Entity,
                _ => null,
            };
        }

        if (entity is null)
        {
            return [];
        }

        // A collection is not selected inside the elements of another one (ORM037).
        var references = MemberItems
            .References(entity, subject)
            .Where(x => !isOfElements || !IsCollection(entity, x.Label));

        // A reference is taken with what of it is taken, save where one member of each element is named.
        var shaped =
            expected.IsOpened || expected.IsAlone
                ? references
                : references.Select(x => WithKey(x, entity, types));

        return MemberItems
            .Properties(entity, subject)
            .Concat(shaped)
            .Where(x => !expected.Written.Contains(x.Label));
    }

    // With the key of the entity that it refers to, which is the least that says which one it is.
    private static Completion WithKey(Completion reference, CatalogEntity holder, ScopeTypes types)
    {
        var referred = types.MemberOf(new ReceiverType.OfRow(holder), reference.Label) switch
        {
            ReceiverType.OfRow row => row.Entity,
            ReceiverType.OfRows rows => rows.Entity,
            _ => null,
        };

        if (referred is null)
        {
            return reference;
        }

        var key = string.Join(", ", EntityColumns.KeyMemberNames(referred.Model));

        return key.Length == 0
            ? reference
            : reference with
            {
                Written = $"{reference.Label}: {{ {key} }}",
                Snippet = $"{reference.Label}: {{ ${{0:{key}}} }}",
            };
    }

    private static IEnumerable<Completion> CollectionsOfRows(
        CursorScope scope,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(scope, subject.Catalog, subject.Module);

        foreach (var row in scope.Names.Where(x => x.Origin == NameOrigin.Row))
        {
            if (types.RowOf(row.Text) is not { } entity)
            {
                continue;
            }

            foreach (var reference in MemberItems.ReferencesToRows(entity, subject))
            {
                if (IsCollection(entity, reference.Label))
                {
                    yield return reference with
                    {
                        Label = row.Text + (row.MayHaveNoRow ? "?." : ".") + reference.Label,
                        Rank = CompletionRank.Likely,
                    };
                }
            }
        }
    }

    private static bool IsCollection(CatalogEntity entity, string reference) =>
        entity.Model.References.Any(x => x.Name == reference && x.Kind != ReferenceKind.Ref);

    // A name of the unit has no comment of its own, and finding that out would read every unit of the file.
    private static Completion NameOf(ScopedName name) =>
        new(name.Text, KindOf(name.Origin))
        {
            Detail = name.Entity ?? DetailOf(name.Origin),
            Rank = CompletionRank.Likely,
        };

    public static CompletionKind KindOf(NameOrigin origin) =>
        origin switch
        {
            NameOrigin.Row => CompletionKind.Row,
            NameOrigin.Let => CompletionKind.Let,
            _ => CompletionKind.Lambda,
        };

    public static string DetailOf(NameOrigin origin) => origin == NameOrigin.Let ? "let" : "lambda";
}
