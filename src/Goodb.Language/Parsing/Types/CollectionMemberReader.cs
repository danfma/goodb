using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>A collection member as its type says it, before its annotations.</summary>
/// <param name="Reference">The member.</param>
/// <param name="First">Where its type begins.</param>
internal readonly record struct CollectionMember(ReferenceModel Reference, Token First);

/// <summary>The options of a collection as read, before what annotations said is added.</summary>
/// <param name="Declaration">The member and its type, without options.</param>
/// <param name="Parentheses">The options as written.</param>
/// <param name="Declared">What they say.</param>
internal sealed record WrittenCollectionOptions(
    string Declaration,
    IReadOnlyList<WrittenOption> Parentheses,
    DeclaredOptions Declared
);

/// <summary>
/// Reads the type of a collection member, written out or an alias of a collection (035), and the options in parentheses
/// after it (034).
/// </summary>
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

    /// <summary>Reads the options after the type, if any.</summary>
    /// <param name="member">The member, whose type is the last that was read.</param>
    public WrittenCollectionOptions ReadOptions(CollectionMember member)
    {
        var declaration = $"{member.Reference.Name}: {tokens.TextFrom(member.First)}";
        var (parentheses, declared) = CollectionOptions.Read(tokens, member.Reference.Kind);

        return new WrittenCollectionOptions(declaration, parentheses, declared);
    }

    /// <summary>
    /// The member with what its options say, those of <paramref name="removed"/> among them.
    /// </summary>
    /// <param name="member">The member.</param>
    /// <param name="written">What its parentheses say.</param>
    /// <param name="removed">The annotations of the member that options replaced.</param>
    public ReferenceModel Declare(
        CollectionMember member,
        WrittenCollectionOptions written,
        IReadOnlyList<Annotation> removed
    )
    {
        var reference = member.Reference;

        var options = RemovedCollectionAnnotation.Declare(
            tokens,
            removed,
            written.Parentheses,
            reference.Kind,
            written.Declaration,
            written.Declared
        );

        return reference with
        {
            Order = options.Order,
            Index = options.Index,
            Start = options.Start,
            Key = options.Key,
            Owner = options.Owner,
            IsOptionRefused = options.IsRefused,
        };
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
        var meaning = brokenTypes.ResolveRecording(names, written.Text);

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
