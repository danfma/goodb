using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The names of the generated files. Roslyn refuses some characters and two files of one name, whatever their case,
/// and either takes every generated file down. A name is made of a stem, which says what is in the file, and of its
/// source, which tells apart two that come to one stem.
/// </summary>
internal static class SourceFileNames
{
    // What Roslyn takes beside letters and digits.
    private const string Punctuation = ".,-+`_ ()[]{}";

    public static string EntityStem(string @namespace, string entity) => @namespace + "." + entity;

    public static string BindingStem(string @namespace, string entity) =>
        @namespace + "." + entity + ".Binding";

    public static string QueriesStem(string @namespace, string module, string filePath) =>
        $"{@namespace}.{Naming.ToPascalCase(module)}Queries.{Path.GetFileNameWithoutExtension(filePath)}";

    public static string CommandsStem(string @namespace, string module, string filePath) =>
        $"{@namespace}.{Naming.ToPascalCase(module)}Commands.{Path.GetFileNameWithoutExtension(filePath)}.commands";

    public static string GroupsStem(string @namespace) => @namespace + ".__Groups";

    /// <summary>The stems that more than one source claims, in upper case and ordered; usually none.</summary>
    public static EquatableArray<string> Shared(IEnumerable<(string Stem, string Source)> claims) =>
        new([
            .. claims
                .GroupBy(x => Key(x.Stem), x => x.Source, StringComparer.Ordinal)
                .Where(x => x.Distinct(StringComparer.Ordinal).Count() > 1)
                .Select(x => x.Key)
                .OrderBy(x => x, StringComparer.Ordinal),
        ]);

    /// <summary>
    /// The name of the file of <paramref name="stem"/>. When the stem is in <paramref name="shared"/>, a hash of its
    /// source is added.
    /// </summary>
    public static string Of(string stem, string source, EquatableArray<string> shared) =>
        shared.Contains(Key(stem))
            ? $"{Accepted(stem)}.{Hash(source)}.g.cs"
            : Accepted(stem) + ".g.cs";

    private static string Key(string stem) => Accepted(stem).ToUpperInvariant();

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

    // FNV-1a: the same in every build, which string.GetHashCode is not.
    private static string Hash(string source)
    {
        var hash = 2166136261u;

        foreach (var value in Encoding.UTF8.GetBytes(source))
        {
            hash = unchecked((hash ^ value) * 16777619u);
        }

        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }
}
