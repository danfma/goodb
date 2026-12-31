using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// A method, a property or a <c>::</c> that a function of the language took the place of (105), with the whole new text of
/// that call. Where only a type tells which that is, the expression carries it to who knows the type.
/// </summary>
/// <param name="Location">The whole of what is written.</param>
/// <param name="Removed">What is written.</param>
/// <param name="Text">What is written instead, over a text.</param>
internal sealed record OldForm(LocationInfo Location, string Removed, string Text)
{
    /// <summary>What is written instead over a collection, or null where the form is of no collection.</summary>
    public OldForm? OfCollection { get; init; }

    /// <summary>The same in a list of members, where the last name of the path was that of the member.</summary>
    public OldForm Named(string name) => this with { Text = name + " = " + Text };

    public DiagnosticInfo Problem() =>
        new(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            Location,
            new EquatableArray<string>([$"'{Removed}'", $"'{Text}'"])
        );
}
