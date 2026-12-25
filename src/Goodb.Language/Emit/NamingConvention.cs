using System.Text;

namespace Goodb.SourceGeneration.Emit;

/// <summary>The project-level database naming convention (spec FR-052/FR-053).</summary>
internal enum NamingConvention
{
    /// <summary>Default: map identifiers to <c>snake_case</c> (e.g. <c>RecentPost</c> → <c>recent_post</c>).</summary>
    SnakeCase,

    /// <summary>Use the authored identifier verbatim.</summary>
    Verbatim,
}

/// <summary>
/// Resolves a schema identifier (entity/property name) to its database identifier under the active
/// <see cref="NamingConvention"/> (FR-052/FR-056). Pure, deterministic, build-time string work — no
/// runtime cost. An explicit per-unit override always wins (FR-054).
/// </summary>
internal static class NamingConventions
{
    /// <summary>Parses the project build-property value into a convention (default <see cref="NamingConvention.SnakeCase"/>).</summary>
    public static NamingConvention Parse(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "verbatim" => NamingConvention.Verbatim,
            _ => NamingConvention.SnakeCase,
        };

    /// <summary>
    /// How a convention is written where it is kept: in <c>migrations.lock</c> and in the schema sources of a snapshot.
    /// </summary>
    public static string Written(NamingConvention convention) =>
        convention == NamingConvention.Verbatim ? "verbatim" : "snake_case";

    /// <summary>The convention that <paramref name="written"/> is, or null: unlike <see cref="Parse"/>, no default.</summary>
    public static NamingConvention? FromWritten(string written) =>
        written switch
        {
            "snake_case" => NamingConvention.SnakeCase,
            "verbatim" => NamingConvention.Verbatim,
            _ => null,
        };

    /// <summary>
    /// Resolves a database name: the explicit <paramref name="nameOverride"/> if present, else the convention followed
    /// by <paramref name="suffix"/>.
    /// </summary>
    public static string Resolve(
        string identifier,
        string? nameOverride,
        NamingConvention convention,
        string suffix = ""
    )
    {
        if (!string.IsNullOrEmpty(nameOverride))
        {
            return nameOverride!;
        }

        return convention switch
        {
            NamingConvention.Verbatim => identifier + suffix,
            _ => ToSnakeCase(identifier) + suffix,
        };
    }

    /// <summary>
    /// Maps a <c>snake_case</c> unit name to a <c>PascalCase</c> C# method name (FR-016): splits on
    /// underscores and upper-cases the first letter of each segment. <c>users_by_email</c> →
    /// <c>UsersByEmail</c>, <c>create_user</c> → <c>CreateUser</c>, <c>id</c> → <c>Id</c>. Already-Pascal
    /// input is preserved per segment (no internal letters are lowered).
    /// </summary>
    public static string ToPascalCase(string identifier)
    {
        if (identifier.Length == 0)
        {
            return identifier;
        }

        var sb = new StringBuilder(identifier.Length);
        var atSegmentStart = true;
        foreach (var c in identifier)
        {
            if (c == '_')
            {
                atSegmentStart = true;
                continue;
            }

            sb.Append(atSegmentStart ? char.ToUpperInvariant(c) : c);
            atSegmentStart = false;
        }

        return sb.ToString();
    }

    // Inserts '_' before each interior uppercase letter and lowercases everything; idempotent on
    // already-snake identifiers (no doubled underscores). RecentPost → recent_post, createdAt →
    // created_at, created_at → created_at, id → id.
    private static string ToSnakeCase(string identifier)
    {
        if (identifier.Length == 0)
        {
            return identifier;
        }

        var sb = new StringBuilder(identifier.Length + 4);
        for (var i = 0; i < identifier.Length; i++)
        {
            var c = identifier[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && identifier[i - 1] != '_')
                {
                    sb.Append('_');
                }

                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}
