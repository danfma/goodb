using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;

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

    private string Key => _stem.ToUpperInvariant();

    /// <summary>
    /// The name of the file. When its stem is in <paramref name="shared"/>, a hash of its origin is added.
    /// </summary>
    public string HintName(EquatableArray<string> shared) =>
        shared.Contains(Key) ? $"{_stem}.{StableHash.Of(_origin)}.g.cs" : _stem + ".g.cs";

    /// <summary>The file that goes beside this one with a part of its SQL (095).</summary>
    public SourceFile With(string part) => new($"{_stem}.{part}", $"{part}:{_origin}");

    /// <summary>
    /// The class of the SQL that this file asks for, whose name is as much its own as the one of the file.
    /// </summary>
    public string SqlTypeName(string @namespace, EquatableArray<string> shared)
    {
        var name = new StringBuilder("__");
        var own = _stem.Substring(@namespace.Length + 1);

        foreach (var value in own)
        {
            name.Append(
                char.IsLetterOrDigit(value) ? value.ToString()
                : value == '.' ? "_"
                : value == '_' ? "__"
                : "_x" + ((int)value).ToString("X4", CultureInfo.InvariantCulture)
            );
        }

        if (!IsToldApart(own))
        {
            name.Append('_').Append(StableHash.Of(own));
        }

        if (shared.Contains(Key))
        {
            name.Append('_').Append(StableHash.Of(_origin));
        }

        return name.Append("_Sql").ToString();
    }

    // Written with underscores alone, 'a._b' and 'a_.b' are one name, as are 'a..b' and 'a_b'.
    private static bool IsToldApart(string stem) =>
        stem.All(x => char.IsLetterOrDigit(x) || x is '.' or '_')
        && !stem.Contains("..")
        && !stem.Contains("._")
        && !stem.Contains("_.");

    public static SourceFile Entity(string @namespace, string entity, string schemaPath) =>
        new($"{@namespace}.{entity}", "entity:" + schemaPath);

    /// <summary>
    /// The record of a <c>record</c> (048). Its name is in the origin, as two that differ in case alone, or one and an
    /// entity, are two types of one file.
    /// </summary>
    public static SourceFile Record(string @namespace, string name, string schemaPath) =>
        new($"{@namespace}.{name}", $"record:{name}:{schemaPath}");

    public static SourceFile Binding(string @namespace, string entity, string schemaPath) =>
        new($"{@namespace}.{entity}.Binding", "binding:" + schemaPath);

    /// <summary>
    /// The class that creates the table of a collection (048), which has no type: no name of an entity has a dot.
    /// </summary>
    public static SourceFile CollectionTable(string @namespace, string table, string schemaPath) =>
        new($"{@namespace}.{table}.Table", "table:" + schemaPath);

    /// <summary>The record of the values of the session of a module (041), which all its files share.</summary>
    public static SourceFile SessionValues(string @namespace, SessionRecord record) =>
        new($"{@namespace}.{record.Name}", "session:" + record.Module);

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
