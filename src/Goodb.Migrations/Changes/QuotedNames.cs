using System.Text.RegularExpressions;

namespace Goodb.Migrations.Changes;

/// <summary>The quoted names of a text of SQL, the columns that it reads among them. Its literals are passed over.</summary>
internal static partial class QuotedNames
{
    private const string Name = "name";

    public static IEnumerable<string> In(string sql) =>
        Quoted()
            .Matches(sql)
            .Select(x => x.Groups[Name])
            .Where(x => x.Success)
            .Select(x => x.Value.Replace("\"\"", "\""));

    /// <summary>The text with those of its names that changed under their new ones.</summary>
    public static string Renamed(string sql, IReadOnlyDictionary<string, string> renamed) =>
        Quoted()
            .Replace(
                sql,
                x =>
                    x.Groups[Name] is { Success: true } name
                    && renamed.TryGetValue(name.Value.Replace("\"\"", "\""), out var next)
                        ? $"\"{next.Replace("\"", "\"\"")}\""
                        : x.Value
            );

    // A literal, or a quoted name.
    [GeneratedRegex(@"'(?:[^']|'')*'|""(?<name>(?:[^""]|"""")*)""")]
    private static partial Regex Quoted();
}
