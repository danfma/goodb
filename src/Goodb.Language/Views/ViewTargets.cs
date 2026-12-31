using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Views;

/// <summary>A view where a member names what it refers to or holds (099, <c>ORM689</c>).</summary>
internal static class ViewTargets
{
    public static DiagnosticInfo Refused(ReferenceModel reference) =>
        Problem(
            reference.TargetLocation,
            $"Reference '{reference.Name}' targets '{reference.TargetAsWritten}', a view, and no foreign key refers to one; keep the value and join the view in a query"
        );

    public static DiagnosticInfo Refused(TableCollectionModel collection) =>
        Problem(
            collection.ElementLocation,
            $"Collection '{collection.Name}' holds '{collection.Element}', a view, which has no rows of its own; read the view in a query"
        );

    private static DiagnosticInfo Problem(LocationInfo location, string message) =>
        new(DiagnosticDescriptors.ViewIsNoTable, location, new EquatableArray<string>([message]));
}
