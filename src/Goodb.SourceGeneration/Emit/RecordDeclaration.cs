using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The record of a result as it is declared, without its accessibility, which the file that it is written in gives it
/// (060).
/// </summary>
internal readonly record struct RecordDeclaration
{
    private RecordDeclaration(string text) => Text = text;

    public string Text { get; }

    /// <param name="name">The name of the record.</param>
    /// <param name="members">The parameters of its constructor, each a type and a name.</param>
    public static RecordDeclaration Of(string name, IEnumerable<string> members)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A record has a name.", nameof(name));
        }

        return new($"sealed partial record {name}({string.Join(", ", members)});");
    }

    public static implicit operator string(RecordDeclaration self) => self.Text;
}
