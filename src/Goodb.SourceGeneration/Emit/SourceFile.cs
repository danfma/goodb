using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// A file the generator writes: the stem of its name, which says what is in it, and its origin, which tells apart two
/// that come to one stem. Roslyn refuses some characters in a name and two files of one name, whatever their case,
/// and either takes every generated file down.
/// </summary>
internal readonly record struct SourceFile
{
    // What Roslyn takes beside letters and digits.
    private const string Punctuation = ".,-+`_ ()[]{}";

    private readonly string _stem;
    private readonly string _origin;

    private SourceFile(string stem, string origin)
    {
        _stem = Accepted(stem);
        _origin = origin;
    }

    public static SourceFile Entity(string @namespace, string entity, string schemaPath) =>
        new($"{@namespace}.{entity}", "entity:" + schemaPath);

    public static SourceFile Binding(string @namespace, string entity, string schemaPath) =>
        new($"{@namespace}.{entity}.Binding", "binding:" + schemaPath);

    public static SourceFile Queries(string @namespace, string module, string filePath) =>
        new(
            $"{@namespace}.{Naming.ToPascalCase(module)}Queries.{Path.GetFileNameWithoutExtension(filePath)}",
            "queries:" + filePath
        );

    public static SourceFile Commands(string @namespace, string module, string filePath) =>
        new(
            $"{@namespace}.{Naming.ToPascalCase(module)}Commands.{Path.GetFileNameWithoutExtension(filePath)}.commands",
            "commands:" + filePath
        );

    public static SourceFile Groups(string @namespace) =>
        new(@namespace + ".__Groups", "groups:" + @namespace);

    /// <summary>The stems that more than one of the files has, in upper case and ordered; usually none.</summary>
    public static EquatableArray<string> SharedStems(IEnumerable<SourceFile> files) =>
        new([
            .. files
                .Distinct()
                .GroupBy(x => x.Key, StringComparer.Ordinal)
                .Where(x => x.Count() > 1)
                .Select(x => x.Key)
                .OrderBy(x => x, StringComparer.Ordinal),
        ]);

    /// <summary>
    /// The name of the file. When its stem is in <paramref name="shared"/>, a hash of its origin is added.
    /// </summary>
    public string HintName(EquatableArray<string> shared) =>
        shared.Contains(Key) ? $"{_stem}.{StableHash.Of(_origin)}.g.cs" : _stem + ".g.cs";

    private string Key => _stem.ToUpperInvariant();

    private static string Accepted(string stem)
    {
        var name = new StringBuilder(stem.Length);

        foreach (var value in stem)
        {
            name.Append(
                char.IsLetterOrDigit(value) || Punctuation.IndexOf(value) >= 0 ? value : '_'
            );
        }

        return name.ToString();
    }
}
