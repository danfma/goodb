using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// Turns a collection member with <c>table:</c> into the collection that has a table of its own (048), or says why it
/// cannot have one. What its element is, when it is no value type, is judged once the file has been read.
/// </summary>
internal sealed class TableCollectionDeclaration(
    TokenStream tokens,
    IReadOnlyDictionary<string, ScalarTypeModel> scalars,
    FileImports imports
)
{
    /// <summary>
    /// Whether the parentheses that come next name a table for the collection. Beside <c>order:</c>, which only a
    /// collection of entities takes, <c>table:</c> is an option that the collection of entities does not know.
    /// </summary>
    public bool IsOfTable(ReferenceModel collection)
    {
        var isOfEntities =
            IsNameOfADeclaration(collection.TargetEntity)
            && !scalars.ContainsKey(collection.TargetEntity);

        return Names(CollectionTableOptions.Table)
            && !(isOfEntities && Names(CollectionOptions.Order));
    }

    // Whether the parentheses at the current token have the option.
    private bool Names(string option)
    {
        if (tokens.Current.Kind != TokenKind.LeftParen)
        {
            return false;
        }

        for (var offset = 1; ; offset++)
        {
            var token = tokens.PeekAt(offset);

            if (token.Kind is TokenKind.RightParen or TokenKind.Semicolon or TokenKind.EndOfFile)
            {
                return false;
            }

            if (
                token.Kind == TokenKind.Identifier
                && token.Text == option
                && tokens.PeekAt(offset + 1).Kind == TokenKind.Colon
            )
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Reads the options and the annotations after the type of the member and gives its collection, or null after
    /// reporting why it is none. What ends the member is for the caller to read.
    /// </summary>
    /// <param name="member">The member, whose type is the last that was read.</param>
    /// <param name="inFront">The annotations in front of its name, where they stood before (038).</param>
    /// <param name="entity">The entity that declares it.</param>
    public TableCollectionModel? Declare(
        CollectionMember member,
        IReadOnlyList<Annotation> inFront,
        string entity
    )
    {
        var collection = member.Reference;
        var name = collection.Name;
        var type = tokens.TextFrom(member.First);
        var table = CollectionTableOptions.Read(tokens, collection.Kind);
        var isOptional = tokens.Accept(TokenKind.Question) || member.IsOptional;
        var annotations = new LineAnnotations(inFront, AnnotationReader.ReadForMember(tokens));
        MemberNamesInAnnotations.Say(tokens.Said, annotations.All, entity, isOfEntity: false);
        annotations.ReportOldPlace(tokens, "a member", x => $"{name}: {type}{x}");

        DeclarationAnnotations.Read(
            tokens,
            annotations.All,
            new AnnotationTarget(DeclarationKind.Collection, name, entity)
        );

        if (isOptional)
        {
            tokens.Report(
                DiagnosticDescriptors.OptionalValueCollection,
                collection.NameLocation!,
                name
            );
        }

        if (collection.Kind == ReferenceKind.Bag)
        {
            tokens.Report(DiagnosticDescriptors.BagWithTable, collection.NameLocation!, name);

            return null;
        }

        var key =
            collection.Kind == ReferenceKind.Map
                ? KeyOf(name, member.DeclaredKey!, member.KeyLocation ?? collection.TargetLocation)
                : null;

        var element = ElementOf(name, collection.TargetEntity, collection.TargetLocation);

        if (
            table is null
            || element is null
            || isOptional
            || (collection.Kind == ReferenceKind.Map && key is null)
        )
        {
            return null;
        }

        return new TableCollectionModel(
            name,
            collection.Kind,
            element,
            key,
            table,
            collection.NameLocation!,
            collection.TargetLocation
        );
    }

    private string? KeyOf(string collection, string written, LocationInfo location)
    {
        if (TypeOf(collection, written, location) is not { } type)
        {
            return null;
        }

        if (ValueCollectionType.KeyTypes.Contains(type))
        {
            return type;
        }

        if (IsNameOfADeclaration(type))
        {
            tokens.Report(DiagnosticDescriptors.EntityInCollectionTable, location, written);
        }
        else
        {
            ReportUnusable(
                collection,
                written,
                type,
                "a key",
                ValueCollectionType.KeyTypes,
                location
            );
        }

        return null;
    }

    // A name that is no value type is left as it is: that of a record, or of what is reported when the file is read.
    private string? ElementOf(string collection, string written, LocationInfo location)
    {
        if (TypeOf(collection, written, location) is not { } type)
        {
            return null;
        }

        if (
            ValueCollectionType.ElementTypes.Contains(type)
            || IsNameOfADeclaration(type)
            || RecordWord.Is(type)
        )
        {
            return type;
        }

        ReportUnusable(
            collection,
            written,
            type,
            "an element",
            ValueCollectionType.ElementTypes,
            location
        );

        return null;
    }

    // The type that 'written' stands for, or null for a scalar whose constraints a table of a collection has no place
    // for.
    private string? TypeOf(string collection, string written, LocationInfo location)
    {
        // A scalar that several other modules declare, which types nothing until the module is written (049).
        if (imports.Ambiguous.FirstOrDefault(x => x.Written == written) is { } ambiguous)
        {
            tokens.Report(
                AmbiguousName.Told(location, collection, ambiguous.Written, ambiguous.Modules)
            );

            return null;
        }

        if (!scalars.TryGetValue(written, out var scalar))
        {
            return written;
        }

        // A collection of values holds neither a C# type of the user (045) nor a column type (044).
        if (scalar.CSharp is not null)
        {
            tokens.Report(
                DiagnosticDescriptors.CSharpTypeInCollection,
                location,
                written,
                scalar.BaseDslType
            );

            return null;
        }

        if (scalar.ColumnType is { } columnType)
        {
            tokens.Report(
                DiagnosticDescriptors.UnusableColumnType,
                location,
                $"Collection '{collection}' of '{written}'",
                columnType.Sql,
                "a collection of values has no column type"
            );

            return null;
        }

        // The members of a 'record' do have a size (079).
        if (scalar.Size is not null)
        {
            tokens.Report(
                DiagnosticDescriptors.MisplacedTypeSize,
                location,
                $"Collection '{collection}' of '{written}'",
                "a value of a collection has no declaration to say it; a member of a 'record' has one"
            );

            return null;
        }

        if (scalar.Constraints.Count == 0)
        {
            return scalar.BaseDslType;
        }

        tokens.Report(
            DiagnosticDescriptors.ConstrainedScalarInCollection,
            location,
            written,
            collection
        );

        return null;
    }

    private static bool IsNameOfADeclaration(string type) =>
        !TypeMap.TryMap(type, out _)
        && type.Length > 0
        && !QualifiedTypeName.LooksLikeValueType(type);

    private void ReportUnusable(
        string collection,
        string written,
        string type,
        string part,
        IReadOnlyList<string> accepted,
        LocationInfo location
    )
    {
        if (!TypeMap.TryMap(type, out _) && QualifiedTypeName.LooksLikeValueType(type))
        {
            tokens.Report(DiagnosticDescriptors.UnknownPropertyType, location, collection, type);

            return;
        }

        tokens.Report(
            DiagnosticDescriptors.UnusableCollectionValueType,
            location,
            written,
            part,
            collection,
            written == type ? string.Empty : $" (a '{type}')",
            string.Join(", ", accepted)
        );
    }
}
