using System.Text.RegularExpressions;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// The query of a view as PostgreSQL parsed it (<c>pg_rewrite.ev_action</c>), without the names of its rows. A column is
/// there by the place of its rows and its own place, and a table by its oid, so two views of one tree read the same,
/// whatever their aliases are and wherever one of them hides another (099, #337).
/// </summary>
/// <remarks>
/// Only what is known to say nothing of the query is taken out. What a server writes otherwise stays, and is a difference.
/// </remarks>
internal readonly partial record struct PostgreSqlViewTree
{
    private PostgreSqlViewTree(string value) => Value = value;

    public string Value { get; }

    /// <param name="action">The text of the rule of the view.</param>
    /// <param name="view">The oid of the view, which PostgreSQL 15 has in the rule too.</param>
    public static PostgreSqlViewTree From(string action, string view)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(view);

        var unnamed = RowName().Replace(action, "{RANGETBLENTRY :eref {ALIAS :colnames ");
        var unplaced = Location().Replace(unnamed, "");

        return new PostgreSqlViewTree(
            Relation().Replace(unplaced, x => x.Groups[1].Value == view ? " :relid view" : x.Value)
        );
    }

    // PostgreSQL writes a backslash before a space, a brace or a parenthesis of a name, so no name looks like this. One that
    // gives names to the columns too is left as it is.
    [GeneratedRegex(
        @"(?<!\\)\{RANGETBLENTRY :alias (?:<>|\{ALIAS :aliasname (?:\\.|[^\\\s(){}])+ :colnames <>\}) :eref \{ALIAS :aliasname (?:\\.|[^\\\s(){}])+ :colnames ",
        RegexOptions.Singleline | RegexOptions.CultureInvariant
    )]
    private static partial Regex RowName();

    // Where in the text of its statement something stood. A name that begins with a digit has a backslash before it.
    [GeneratedRegex(
        @"(?<!\\) :(?:location|stmt_location|stmt_len) -?[0-9]+(?=[ }])",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex Location();

    [GeneratedRegex(
        @"(?<!\\) :relid ([0-9]+)(?: :relkind [vm](?= ))?",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex Relation();
}
