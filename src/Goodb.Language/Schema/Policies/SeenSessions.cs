using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>
/// The session values of a project as one module reads them (123): its own, which name no module, and those of the others,
/// which name theirs. A value is found by both names, so that two of one name are never taken for each other.
/// </summary>
internal static class SeenSessions
{
    /// <summary>The values of each module as <paramref name="module"/> reads them, its own first.</summary>
    public static IReadOnlyList<SessionValueModel> From(
        string module,
        IEnumerable<(string Module, IEnumerable<SessionValueModel> Values)> modules
    ) =>
        [
            .. modules
                .OrderBy(x => x.Module == module ? 0 : 1)
                .ThenBy(x => x.Module, System.StringComparer.Ordinal)
                .SelectMany(
                    x => x.Values,
                    (x, value) => value with { Module = x.Module == module ? null : x.Module }
                ),
        ];

    /// <summary>The value of that name, or null.</summary>
    public static SessionValueModel? Named(
        this IReadOnlyList<SessionValueModel> seen,
        SessionName name
    ) => seen.FirstOrDefault(x => x.Module == name.Module && x.Name == name.Name);

    /// <summary>Whether what reads <paramref name="names"/> has a value of no one type (131), and is not judged.</summary>
    public static bool AreDisputed(
        this IReadOnlyList<SessionValueModel> seen,
        IEnumerable<SessionName> names
    ) =>
        seen.Any(x => x.IsDisputed && x.Module is null)
        || names.Any(x => seen.Named(x) is { IsDisputed: true });

    /// <summary>That no declaration gives the value, and how to write those of that name that other modules have.</summary>
    /// <param name="name">The value, as it is read.</param>
    /// <param name="module">The module of who reads it.</param>
    /// <param name="location">Where it is read.</param>
    /// <param name="others">The modules that declare a value of that name.</param>
    public static DiagnosticInfo Unknown(
        SessionName name,
        string module,
        LocationInfo location,
        IEnumerable<string?> others
    )
    {
        var written = others
            .Select(x => x ?? module)
            .Distinct()
            .OrderBy(x => x, System.StringComparer.Ordinal)
            .Select(x => $"'{SessionName.InModule(x, name.Name).SeenFrom(module).Written}'")
            .ToList();

        var advice =
            written.Count == 0
                ? string.Empty
                : $"; write {string.Join(" or ", written)} for the one that is declared";

        return new DiagnosticInfo(
            DiagnosticDescriptors.UnknownSessionValue,
            location,
            new EquatableArray<string>([name.Written, name.Module ?? module, advice])
        );
    }

    /// <summary>
    /// <see cref="Unknown(SessionName, string, LocationInfo, IEnumerable{string})"/>, among those that are seen by the module of an
    /// entity that reads it.
    /// </summary>
    public static DiagnosticInfo Unknown(
        this IReadOnlyList<SessionValueModel> seen,
        SessionName name,
        EntityModel entity,
        LocationInfo location
    ) =>
        Unknown(
            name,
            entity.Module
                ?? throw new System.InvalidOperationException(
                    $"'{entity.Name}' is judged without the module that it is of."
                ),
            location,
            seen.Where(x => x.Name == name.Name).Select(x => x.Module)
        );
}
