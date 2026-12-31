using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What a module declares, of the kinds that may stand where its name is written.</summary>
internal static class ModuleItems
{
    public static IEnumerable<Completion> Of(
        string module,
        IReadOnlyCollection<CompletionKind> taken,
        CompletionSubject subject,
        ExpectedType? typeExpected = null,
        bool isWritten = false
    )
    {
        var declarations = subject.Files.Where(x => x.ModuleName == module).ToList();

        var declared = declarations
            .SelectMany(x => x.Named)
            .Select(x => (x.Name, Kind: KindOf(x.Kind), x.Location))
            .Where(x =>
                taken.Contains(x.Kind)
                && (
                    x.Kind != CompletionKind.Entity
                    || AcceptsEntity(module, x.Name, typeExpected, isWritten, subject)
                )
            )
            .Concat(
                declarations
                    .SelectMany(x => x.Aliases)
                    .Where(x =>
                        IsTaken(x, module, declarations, taken, typeExpected, isWritten, subject)
                    )
                    .Select(x => (x.Name, Kind: CompletionKind.Alias, x.Location))
            );

        var types = declared
            .Select(x => new Completion(x.Name, x.Kind)
            {
                Detail = $"{module}.{x.Name}",
                Documentation = subject.CommentOf(x.Location),
            })
            .ToList();

        // Where no type stands, what a module gives a value is its functions, when functions are accepted there.
        if (types.Count > 0 || typeExpected is not null)
        {
            return types;
        }

        return taken.Contains(CompletionKind.Function)
            ? FunctionItems.Functions(module, subject)
            : [];
    }

    // An alias stands where what it names does, whether or not the file that is asked about has an alias of its own.
    private static bool IsTaken(
        AliasDeclaration alias,
        string module,
        IReadOnlyList<FileDeclarations> declarations,
        IReadOnlyCollection<CompletionKind> taken,
        ExpectedType? typeExpected,
        bool isWritten,
        CompletionSubject subject
    )
    {
        if (alias.Type is not { } type)
        {
            return false;
        }

        if (type.IsCollection)
        {
            return taken.Contains(CompletionKind.Collection);
        }

        if (TypeMap.TryMap(type.Name, out _))
        {
            return taken.Contains(CompletionKind.ValueType);
        }

        var named = declarations
            .SelectMany(x => x.Named)
            .Where(x => x.Name == type.Name)
            .Select(x => KindOf(x.Kind));

        return named.Any(kind =>
            taken.Contains(kind)
            && (
                kind != CompletionKind.Entity
                || AcceptsEntity(module, type.Name, typeExpected, isWritten, subject)
            )
        );
    }

    // A mutation writes to no view (099).
    private static bool AcceptsEntity(
        string module,
        string name,
        ExpectedType? typeExpected,
        bool isWritten,
        CompletionSubject subject
    )
    {
        var entity = subject.Entities.Meant(QualifiedTypeName.Join(module, name), subject.Module);

        if (isWritten && entity is { Model.IsView: true })
        {
            return false;
        }

        return typeExpected is null
            || (
                entity is not null
                && TypeItems.MayType(
                    typeExpected.Place,
                    entity,
                    typeExpected.Member,
                    typeExpected.NamesItsKey,
                    subject
                )
            );
    }

    private static CompletionKind KindOf(DeclaredName declared) =>
        declared switch
        {
            DeclaredName.Entity => CompletionKind.Entity,
            DeclaredName.Scalar => CompletionKind.Scalar,
            DeclaredName.Record => CompletionKind.Record,
            DeclaredName.Trait => CompletionKind.Trait,
            _ => CompletionKind.Function,
        };
}
