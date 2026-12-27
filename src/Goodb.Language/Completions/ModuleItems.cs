using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What a module declares, of the kinds that may stand where its name is written.</summary>
internal static class ModuleItems
{
    public static IEnumerable<Completion> Of(
        string module,
        IReadOnlyCollection<CompletionKind> taken,
        CompletionSubject subject
    )
    {
        var declarations = subject.Files.Where(x => x.ModuleName == module).ToList();

        var declared = declarations
            .SelectMany(x => x.Named)
            .Select(x => (x.Name, Kind: KindOf(x.Kind), x.Location))
            .Where(x => taken.Contains(x.Kind))
            .Concat(
                declarations
                    .SelectMany(x => x.Aliases)
                    .Where(x => IsTaken(x, declarations, taken))
                    .Select(x => (x.Name, Kind: CompletionKind.Alias, x.Location))
            );

        var types = declared
            .Select(x => new Completion(x.Name, x.Kind)
            {
                Detail = $"{module}.{x.Name}",
                Documentation = subject.CommentOf(x.Location),
            })
            .ToList();

        // Where no type stands, what a module gives a value is its functions.
        return types.Count > 0 ? types : FunctionItems.Functions(module, subject);
    }

    // An alias stands where what it names does, whether or not the file that is asked about has an alias of its own.
    private static bool IsTaken(
        AliasDeclaration alias,
        IReadOnlyList<FileDeclarations> declarations,
        IReadOnlyCollection<CompletionKind> taken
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

        return named.Any(taken.Contains);
    }

    private static CompletionKind KindOf(DeclaredName declared) =>
        declared switch
        {
            DeclaredName.Entity => CompletionKind.Entity,
            DeclaredName.Scalar => CompletionKind.Scalar,
            DeclaredName.Struct => CompletionKind.Struct,
            DeclaredName.Trait => CompletionKind.Trait,
            _ => CompletionKind.Function,
        };
}
