using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// Turns a collection member whose element is a value, not an entity, into the property that is its column (037), or
/// says why it cannot be one.
/// </summary>
internal sealed class ValueCollectionDeclaration(
    TokenStream tokens,
    IReadOnlyDictionary<string, ScalarTypeModel> scalars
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
            || (element.Length > 0 && char.IsLower(element[0]))
        );

    /// <summary>
    /// Reads the options and the annotations after the type of the member and gives its property, or null after
    /// reporting why it is none. What ends the member is for the caller to read.
    /// </summary>
    /// <param name="member">The member, whose type is the last that was read.</param>
    /// <param name="inFront">The annotations in front of its name, where they stood before (038).</param>
    /// <param name="entity">The entity that declares it.</param>
    public PropertyModel? Declare(
        CollectionMember member,
        IReadOnlyList<Annotation> inFront,
        string entity
    )
    {
        var collection = member.Reference;
        var name = collection.Name;

        var type = tokens.TextFrom(member.First);
        CollectionOptions.RefuseForValues(tokens, collection.Kind);
        var isOptional = tokens.Accept(TokenKind.Question) || member.IsOptional;
        var annotations = new LineAnnotations(inFront, AnnotationReader.Read(tokens));
        MemberNamesInAnnotations.Say(tokens.Said, annotations.All, entity, isOfEntity: false);
        annotations.ReportOldPlace(tokens, "a member", x => $"{name}: {type}{x}");

        var declared = DeclarationAnnotations.Read(
            tokens,
            annotations.All,
            new AnnotationTarget(DeclarationKind.ValueCollection, name, entity)
        );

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

        if (element is null || (isMap && key is null) || isOptional)
        {
            return null;
        }

        var columnType = new ValueCollectionType(collection.Kind, element, key);

        return new PropertyModel(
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
        };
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

        if (scalar is { Constraints.Count: > 0 })
        {
            tokens.Report(
                DiagnosticDescriptors.ConstrainedScalarInCollection,
                location,
                written,
                collection
            );

            return null;
        }

        if (scalar?.ColumnType is { } columnType)
        {
            tokens.Report(
                DiagnosticDescriptors.UnusableColumnType,
                location,
                $"Collection '{collection}' of '{written}'",
                columnType.Sql,
                "a column that holds several values is an array, which is not supported"
            );

            return null;
        }

        if (!TypeMap.TryMap(type, out _) && type.Length > 0 && char.IsLower(type[0]))
        {
            tokens.Report(DiagnosticDescriptors.UnknownPropertyType, location, collection, type);

            return null;
        }

        var accepted =
            part == CollectionPart.Key
                ? ValueCollectionType.KeyTypes
                : ValueCollectionType.ElementTypes;

        if (accepted.Contains(type))
        {
            return type;
        }

        tokens.Report(
            DiagnosticDescriptors.UnusableCollectionValueType,
            location,
            written,
            Named(part),
            collection,
            written == type ? string.Empty : $" (a '{type}')",
            string.Join(", ", accepted)
        );

        return null;
    }

    private static string Named(CollectionPart part) =>
        part switch
        {
            CollectionPart.Key => "a key",
            CollectionPart.Value => "a value",
            _ => "an element",
        };

    // The place of a type in the collection, which says what it can be.
    private enum CollectionPart
    {
        Key,
        Value,
        Element,
    }
}
