using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>A collection member as its type says it, before its annotations.</summary>
/// <param name="Reference">The member.</param>
/// <param name="First">Where its type begins.</param>
internal readonly record struct CollectionMember(ReferenceModel Reference, Token First);

/// <summary>Reads the type of a collection member: written out, or an alias of a collection (035).</summary>
internal sealed class CollectionMemberReader(
    TokenStream tokens,
    ModuleNames names,
    IReadOnlyDictionary<string, ScalarTypeModel> scalars,
    BrokenTypeUses brokenTypes
)
{
    /// <summary>The member whose collection type is written out, or none when it says nothing to keep.</summary>
    public CollectionMember? Read(Token nameToken)
    {
        if (CollectionSyntax.Read(tokens) is not { } collection)
        {
            return null;
        }

        var keyType = collection.Key is { } key ? TypeInside(key) : null;

        if (collection.Key is not null && keyType is null)
        {
            tokens.SkipStatement();

            return null;
        }

        if (TypeInside(collection.Element) is not { } element)
        {
            tokens.SkipStatement();

            return null;
        }

        var reference = CollectionOf(
            nameToken,
            collection.Element,
            collection.ToTypeReference() with
            {
                Name = element,
                KeyType = keyType,
            },
            names.Find(collection.Element.Text)?.Name
        );

        return new CollectionMember(reference, collection.First);
    }

    /// <summary>The member whose type is <paramref name="alias"/>, which stands for a collection.</summary>
    public CollectionMember ReadAliased(Token nameToken, ModuleAlias alias)
    {
        var written = tokens.Advance();
        var reference = CollectionOf(nameToken, written, alias.Type!, alias.Name);

        return new CollectionMember(reference, written);
    }

    // The one place where a collection member is made of its type, so that what a type says is carried once.
    private ReferenceModel CollectionOf(
        Token nameToken,
        Token target,
        TypeReference type,
        string? alias
    )
    {
        if (type.KeyType is { } declaredKey)
        {
            brokenTypes.RecordIfBrokenScalar(declaredKey);
        }

        // A custom scalar counts as its base, as the type of a member does.
        var keyType =
            type.KeyType is { } key && scalars.TryGetValue(key, out var scalar)
                ? scalar.BaseDslType
                : type.KeyType;

        return new ReferenceModel(
            nameToken.Text,
            type.Name,
            type.Kind,
            keyType,
            IsRequired: false,
            tokens.LocationOf(target),
            NameLocation: tokens.LocationOf(nameToken)
        )
        {
            Alias = alias,
        };
    }

    // The type of a key or of an element: a name, which a broken alias and an alias of a collection do not give.
    private string? TypeInside(Token written)
    {
        var alias = names.Find(written.Text);

        switch (alias)
        {
            case null:
                return written.Text;
            case { Type: { IsCollection: false } type }:
                return type.Name;
            case { Type: not null }:
                tokens.Report(
                    DiagnosticDescriptors.SyntaxError,
                    tokens.LocationOf(written),
                    $"'{written.Text}' is a collection, and a collection takes none"
                );

                return null;
            default:
                brokenTypes.Record();

                return null;
        }
    }
}
