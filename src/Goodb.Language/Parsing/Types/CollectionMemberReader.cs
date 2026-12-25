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

        var keyType = collection.Key is { } key ? TypeInside(key)?.Type : null;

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
                Name = element.Type,
                KeyType = keyType,
            },
            element.Alias
        );

        return new CollectionMember(reference, collection.First);
    }

    /// <summary>The member whose type is an alias of a collection.</summary>
    public CollectionMember ReadAliased(Token nameToken, AliasMeaning.OfCollection alias)
    {
        var written = tokens.Advance();
        var reference = CollectionOf(nameToken, written, alias.Collection, alias.Alias);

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

    // The type of a key or of an element, with the alias it is written with: a name, which a broken alias and an
    // alias of a collection do not give.
    private (string Type, string? Alias)? TypeInside(Token written)
    {
        var meaning = names.Resolve(written.Text);
        brokenTypes.RecordIfBroken(meaning);

        switch (meaning)
        {
            case AliasMeaning.None:
                return (written.Text, null);
            case AliasMeaning.OfType alias:
                return (alias.Type, alias.Alias);
            case AliasMeaning.OfCollection:
                tokens.Report(
                    DiagnosticDescriptors.SyntaxError,
                    tokens.LocationOf(written),
                    $"'{written.Text}' is a collection, and a collection takes none"
                );

                return null;
            default:
                return null;
        }
    }
}
