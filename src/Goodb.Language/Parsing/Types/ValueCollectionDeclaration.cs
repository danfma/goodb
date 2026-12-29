using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>Why a collection of values cannot hold what a word names.</summary>
internal enum ValueRefusal
{
    CSharpScalar,
    ConstrainedScalar,
    ColumnTypeScalar,
    SizedScalar,
    UnknownType,
    UnusableType,
}

/// <summary>
/// Turns a collection member whose element is a value, not an entity, into the property that is its column (037) or
/// into what reads it from the entity that holds the values (047), or says why it cannot be either.
/// </summary>
internal sealed class ValueCollectionDeclaration(
    TokenStream tokens,
    IReadOnlyDictionary<string, ScalarTypeModel> scalars,
    FileImports imports
)
{
    /// <summary>
    /// Whether the elements of the collection are values: of a value type or a scalar, or of a word that can only be a
    /// mistyped value type. Every other name is that of an entity.
    /// </summary>
    public bool IsOfValues(ReferenceModel collection) =>
        collection.TargetEntity is var element
        && (
            TypeMap.TryMap(element, out _)
            || scalars.ContainsKey(element)
            || QualifiedTypeName.LooksLikeValueType(element)
        );

    /// <summary>
    /// Whether the options that come next say that the values are a member of an entity (047): <c>from:</c>, or the
    /// <c>value:</c> that only goes with it. Nothing is read.
    /// </summary>
    public bool IsReadFromEntity() =>
        OffsetOfOption(CollectionOptions.From) is not null
        || OffsetOfOption(CollectionOptions.Value) is not null;

    /// <summary>
    /// Reads the options and the annotations after the type of a member whose values an entity holds (047) and gives
    /// what reads them, or null after reporting why nothing does.
    /// </summary>
    /// <param name="member">The member, whose type is the last that was read.</param>
    /// <param name="inFront">The annotations in front of its name.</param>
    /// <param name="entity">The entity that declares it.</param>
    public ReferenceModel? DeclareRead(
        CollectionMember member,
        IReadOnlyList<Annotation> inFront,
        string entity
    )
    {
        var collection = member.Reference;
        var name = collection.Name;
        var from = NameAfter(CollectionOptions.From);

        if (
            CollectionOptionsReader.Read(
                tokens,
                from?.Text,
                collection.Kind,
                ReadAskedOf(member, isFromEntity: true)
            )
            is not { } written
        )
        {
            return null;
        }

        var isOptional = tokens.Accept(TokenKind.Question) || member.IsOptional;
        var annotations = new LineAnnotations(inFront, AnnotationReader.ReadForMember(tokens));
        MemberNamesInAnnotations.Say(tokens.Said, annotations.All, entity, isOfEntity: false);

        DeclarationAnnotations.Read(
            tokens,
            annotations.All,
            new AnnotationTarget(DeclarationKind.Collection, name, entity)
        );

        var source = NamedBy(written, CollectionOptions.From, collection);
        var value = NamedBy(written, CollectionOptions.Value, collection);
        var isMap = collection.Kind == ReferenceKind.Map;

        var key = isMap
            ? TypeOf(
                name,
                member.DeclaredKey!,
                CollectionPart.Key,
                member.KeyLocation ?? collection.TargetLocation
            )
            : null;

        var element = TypeOf(
            name,
            collection.TargetEntity,
            isMap ? CollectionPart.Value : CollectionPart.Element,
            collection.TargetLocation
        );

        if (isOptional)
        {
            tokens.Report(
                DiagnosticDescriptors.OptionalValueCollection,
                collection.NameLocation!,
                name
            );
        }

        var declared = CollectionOptions.Declare(
            tokens,
            [.. written.Where(x => IsOfTheCollection(x, collection))],
            collection.Kind
        );

        if (source is null || value is null || element is null || (isMap && key is null))
        {
            return null;
        }

        return isOptional
            ? null
            : collection with
            {
                TargetEntity = source.Name,
                TargetLocation = source.Location,
                Alias = null,
                Order = declared.Order,
                Index = declared.Index,
                Start = declared.Start,
                Key = declared.Key,
                Owner = declared.Owner,
                IsOptionRefused = declared.IsRefused,
                Storage = new EntityMemberStorage(element, value.Name, value.Location),
            };
    }

    // What 'from:' and 'value:' do not say themselves. The values of a set tell themselves apart.
    private bool IsOfTheCollection(WrittenOption option, ReferenceModel collection)
    {
        if (option.Name is CollectionOptions.From or CollectionOptions.Value)
        {
            return false;
        }

        if (CollectionOptions.TakesInRead(collection.Kind, option.Name))
        {
            return true;
        }

        RefuseRead(
            option.Location,
            "the values of a set tell themselves apart, so it has no 'key:'"
        );

        return false;
    }

    // The one name that the option says, or null after reporting that it says none.
    private NamedOption? NamedBy(
        IReadOnlyList<WrittenOption> written,
        string option,
        ReferenceModel collection
    )
    {
        var found = written.Where(x => x.Name == option).ToList();

        if (found.Count == 0)
        {
            RefuseRead(
                collection.NameLocation!,
                $"'{collection.Name}' reads values of an entity, so it says both 'from:', the entity, and 'value:', its member"
            );

            return null;
        }

        var said = found[0];

        if (found.Count > 1)
        {
            RefuseRead(found[1].Location, $"'{option}' is written twice");

            return null;
        }

        if (said.IsBracketed || said.Values[0] is not { IsName: true, IsDescending: false } value)
        {
            var named = option == CollectionOptions.From ? "one entity" : "one member of it";
            RefuseRead(said.Location, $"'{option}:' names {named}, without quotes");

            return null;
        }

        return new NamedOption(value.Text, said.Location);
    }

    private void RefuseRead(LocationInfo location, string problem) =>
        tokens.Report(DiagnosticDescriptors.InvalidReadOfValues, location, problem);

    // The name written after 'option:', if one is.
    // With the module in front of it, where one is written (049).
    private Token? NameAfter(string option)
    {
        if (
            OffsetOfOption(option) is not { } offset
            || tokens.PeekAt(offset + 2) is not { Kind: TokenKind.Identifier } name
        )
        {
            return null;
        }

        return
            tokens.PeekAt(offset + 3).Kind == TokenKind.Dot
            && tokens.PeekAt(offset + 4) is { Kind: TokenKind.Identifier } last
            ? name with
            {
                Text = QualifiedTypeName.Join(name.Text, last.Text),
                Length = last.Start + last.Length - name.Start,
            }
            : name;
    }

    // Where the option of this name stands in the parentheses that come next, counted from the current token.
    private int? OffsetOfOption(string option)
    {
        if (tokens.Current.Kind != TokenKind.LeftParen)
        {
            return null;
        }

        for (var offset = 1; ; offset++)
        {
            var token = tokens.PeekAt(offset);

            if (
                token.Kind
                is TokenKind.RightParen
                    or TokenKind.Semicolon
                    or TokenKind.LeftBrace
                    or TokenKind.RightBrace
                    or TokenKind.EndOfFile
            )
            {
                return null;
            }

            var startsOption =
                tokens.PeekAt(offset - 1).Kind is TokenKind.LeftParen or TokenKind.Comma;

            if (
                startsOption
                && token.Kind == TokenKind.Identifier
                && token.Text == option
                && tokens.PeekAt(offset + 1).Kind == TokenKind.Colon
            )
            {
                return offset;
            }
        }
    }

    /// <summary>
    /// Reads the options and the annotations after the type of the member and gives what it declares, or null after
    /// reporting why it is none. What ends the member is for the caller to read.
    /// </summary>
    /// <param name="member">The member, whose type is the last that was read.</param>
    /// <param name="inFront">The annotations in front of its name, where they stood before (038).</param>
    /// <param name="entity">The entity that declares it.</param>
    /// <param name="isRecord">Whether the enclosing declaration is a <c>record</c>.</param>
    public ValueMember? Declare(
        CollectionMember member,
        IReadOnlyList<Annotation> inFront,
        string entity,
        bool isRecord = false
    )
    {
        var collection = member.Reference;
        var name = collection.Name;

        var type = tokens.TextFrom(member.First);
        CollectionOptions.RefuseForValues(
            tokens,
            collection.Kind,
            ReadAskedOf(member, isFromEntity: false)
        );
        var isOptional = tokens.Accept(TokenKind.Question) || member.IsOptional;
        var annotations = new LineAnnotations(inFront, AnnotationReader.ReadForMember(tokens));
        MemberNamesInAnnotations.Say(tokens.Said, annotations.All, entity, isOfEntity: false);
        annotations.ReportOldPlace(tokens, "a member", x => $"{name}: {type}{x}");

        var declared = DeclarationAnnotations.Read(
            tokens,
            annotations.All,
            new AnnotationTarget(DeclarationKind.ValueCollection, name, entity)
            {
                IsRecordMember = isRecord,
            }
        );

        var isMap = collection.Kind == ReferenceKind.Map;

        var key = isMap
            ? KeyTypeOf(name, member.DeclaredKey!, member.KeyLocation ?? collection.TargetLocation)
            : null;

        var element = TypeOf(
            name,
            collection.TargetEntity,
            isMap ? CollectionPart.Value : CollectionPart.Element,
            collection.TargetLocation
        );

        if (isOptional)
        {
            tokens.Report(
                DiagnosticDescriptors.OptionalValueCollection,
                collection.NameLocation!,
                name
            );
        }

        if (element is null || (isMap && key is null) || isOptional)
        {
            return null;
        }

        var columnType = new ValueCollectionType(collection.Kind, element, key);

        var property = new PropertyModel(
            name,
            columnType.Name,
            columnType.ClrType,
            IsNullable: false,
            IsPrimary: false,
            IsConcurrency: false,
            declared.Column,
            NameLocation: collection.NameLocation
        )
        {
            Alias = member.WholeAlias,
            Place = CollectionStorage.Column,
        };

        return new ValueMember(property) { Indexes = declared.Indexes };
    }

    /// <summary>
    /// Why the collection cannot hold what <paramref name="scalar"/>, or without one <paramref name="type"/>, names; null
    /// where it can.
    /// </summary>
    public static ValueRefusal? RefusalOf(ScalarTypeModel? scalar, string type, TypePlace place)
    {
        if (scalar is { CSharp: not null })
        {
            return ValueRefusal.CSharpScalar;
        }

        if (scalar is { Constraints.Count: > 0 })
        {
            return ValueRefusal.ConstrainedScalar;
        }

        if (scalar?.ColumnType is not null)
        {
            return ValueRefusal.ColumnTypeScalar;
        }

        if (scalar?.Size is not null)
        {
            return ValueRefusal.SizedScalar;
        }

        if (!TypeMap.TryMap(type, out _) && QualifiedTypeName.LooksLikeValueType(type))
        {
            return ValueRefusal.UnknownType;
        }

        return AcceptedTypes.At(place).Values.Contains(type) ? null : ValueRefusal.UnusableType;
    }

    // What only a completion reads: none is made where none is asked for.
    private ReadValues? ReadAskedOf(CollectionMember member, bool isFromEntity) =>
        tokens.Asked is null
            ? null
            : new ReadValues(
                BaseOf(member.Reference.TargetEntity),
                member.DeclaredKey is { } key ? BaseOf(key) : null,
                isFromEntity
            );

    private string BaseOf(string written) =>
        scalars.TryGetValue(written, out var scalar) ? scalar.BaseDslType : written;

    // As TypeOf, but for a key that several declarations of other files may be, which is said before anything else.
    private string? KeyTypeOf(string collection, string written, LocationInfo location)
    {
        if (imports.Ambiguous.FirstOrDefault(x => x.Written == written) is { } ambiguous)
        {
            tokens.Report(
                AmbiguousName.Told(location, collection, ambiguous.Written, ambiguous.Modules)
            );

            return null;
        }

        return TypeOf(collection, written, CollectionPart.Key, location);
    }

    // The value type that 'written' names, or null after reporting why the collection cannot hold it.
    private string? TypeOf(
        string collection,
        string written,
        CollectionPart part,
        LocationInfo location
    )
    {
        var type = scalars.TryGetValue(written, out var scalar) ? scalar.BaseDslType : written;
        var place = part == CollectionPart.Key ? TypePlace.MemberKey : TypePlace.MemberElement;

        switch (RefusalOf(scalar, type, place))
        {
            case ValueRefusal.CSharpScalar:
                tokens.Report(
                    DiagnosticDescriptors.CSharpTypeInCollection,
                    location,
                    written,
                    type
                );

                return null;
            case ValueRefusal.ColumnTypeScalar:
                tokens.Report(
                    DiagnosticDescriptors.UnusableColumnType,
                    location,
                    $"Collection '{collection}' of '{written}'",
                    scalar!.ColumnType!.Value.Sql,
                    "a column that holds several values is an array, which is not supported"
                );

                return null;
            case ValueRefusal.SizedScalar:
                tokens.Report(
                    DiagnosticDescriptors.MisplacedTypeSize,
                    location,
                    $"Collection '{collection}' of '{written}'",
                    "a value of a collection has no column of its own"
                );

                return null;
            case ValueRefusal.ConstrainedScalar:
                tokens.Report(
                    DiagnosticDescriptors.ConstrainedScalarInCollection,
                    location,
                    written,
                    collection
                );

                return null;
            case ValueRefusal.UnknownType:
                tokens.Report(
                    DiagnosticDescriptors.UnknownPropertyType,
                    location,
                    collection,
                    type
                );

                return null;
            case ValueRefusal.UnusableType:
                tokens.Report(
                    DiagnosticDescriptors.UnusableCollectionValueType,
                    location,
                    written,
                    Named(part),
                    collection,
                    written == type ? string.Empty : $" (a '{type}')",
                    string.Join(", ", AcceptedTypes.At(place).Values)
                );

                return null;
            default:
                return type;
        }
    }

    private static string Named(CollectionPart part) =>
        part switch
        {
            CollectionPart.Key => "a key",
            CollectionPart.Value => "a value",
            _ => "an element",
        };

    // What 'from:' or 'value:' names, and where.
    private sealed record NamedOption(string Name, LocationInfo Location);

    // The place of a type in the collection, which says what it can be.
    private enum CollectionPart
    {
        Key,
        Value,
        Element,
    }
}
