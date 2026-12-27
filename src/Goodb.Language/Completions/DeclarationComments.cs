using System.Runtime.CompilerServices;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Documentation;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// The comments above the declarations of files, each file read once for as long as its text is the same one: reading
/// every file whose declarations are listed is most of what a completion would cost. For one thread at a time.
/// </summary>
internal sealed class DeclarationComments
{
    // By the text itself, not by what it says: a text that nothing else holds goes, and its reading with it.
    private readonly ConditionalWeakTable<string, FileReading> _readings = new();

    public string? Above(LocationInfo name, string text, NamingConvention convention)
    {
        if (!_readings.TryGetValue(text, out var reading) || !reading.Is(name.FilePath, convention))
        {
            reading = new FileReading(
                name.FilePath,
                convention,
                WrittenDeclaration.In(name.FilePath, text, convention)
            );

            _readings.Remove(text);
            _readings.Add(text, reading);
        }

        return reading.Declarations(name)?.Comment;
    }

    private sealed record FileReading(
        string Path,
        NamingConvention Convention,
        System.Func<LocationInfo, WrittenDeclaration?> Declarations
    )
    {
        public bool Is(string path, NamingConvention convention) =>
            Path == path && Convention == convention;
    }
}
