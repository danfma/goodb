using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// What a person runs to have the view of the migrations again (099). <c>DROP VIEW</c> takes the grants of the view with it,
/// so it is said only where PostgreSQL does not replace the view.
/// </summary>
internal static class PostgreSqlViewCorrection
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    /// <param name="view">The view of the migrations.</param>
    /// <param name="replacement">Whether it can take the place of the one that is there.</param>
    /// <param name="otherOptions">The options of the one that is there beside <c>security_invoker</c>, or empty.</param>
    public static string Of(ResolvedView view, ViewReplacement replacement, string otherOptions)
    {
        var lost = Losing(otherOptions);

        if (view.IsMaterialized)
        {
            return "PostgreSQL replaces no materialized view. Drop it, and run the 'CREATE MATERIALIZED VIEW' that "
                + $"'goodb migration script' writes, with its indexes. {lost}";
        }

        var drop =
            $"Drop it, and run the 'CREATE VIEW' that 'goodb migration script' writes. {lost}";

        return replacement switch
        {
            ViewReplacement.Taken => Replacing(view, otherOptions),
            ViewReplacement.Refused =>
                $"PostgreSQL does not replace it, since its columns are others. {drop}",
            _ =>
                $"{Replacing(view, otherOptions)} Where PostgreSQL refuses that, its columns are others. {drop}",
        };
    }

    private static string Replacing(ResolvedView view, string otherOptions)
    {
        var statement = Renderer.ReplaceView(view.Name, view.Columns, view.Statement, view.Binds);

        var options =
            otherOptions.Length == 0
                ? string.Empty
                : $" It sets its options anew: {otherOptions} goes, unless you add it to the WITH.";

        return $"Run: {statement}; It keeps its grants, its owner and what reads it.{options}";
    }

    private static string Losing(string otherOptions)
    {
        var options =
            otherOptions.Length == 0 ? string.Empty : $", and its options ({otherOptions}),";

        return $"Its grants, its owner and its comments{options} go with it, and have to be given again. Every view that "
            + "reads it goes before it and is made again after, and loses its own.";
    }
}
