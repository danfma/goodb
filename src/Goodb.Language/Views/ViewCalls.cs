using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Views;

/// <summary>A call of a function of the database (042) in the query of a view (099).</summary>
/// <param name="Module">The module of the function.</param>
/// <param name="Function">The name of the function.</param>
internal readonly record struct ViewCall(string Module, string Function);

/// <summary>The functions of the database that the query of a view calls.</summary>
internal static class ViewCalls
{
    /// <summary>Each call of <paramref name="view"/> in the order written; none of an external view, which has no query.</summary>
    /// <param name="view">The view.</param>
    /// <param name="module">Its module, whose functions are called without one.</param>
    /// <param name="declares">
    /// Whether that module declares a function of the name: a name of the language (105) that is written alone is then its
    /// call, which the file of the view does not say.
    /// </param>
    public static IEnumerable<ViewCall> Of(
        EntityModel view,
        string module,
        System.Func<string, bool> declares
    ) =>
        view.View?.Query is { } query
            ? query
                .Body.Expressions.OfType<FunctionExpression>()
                .Where(x => x.IsOfTheDatabase || (x.IsNamedAlone && declares(x.Name)))
                .Select(x => new ViewCall(x.IsOfTheDatabase ? x.Library ?? module : module, x.Name))
            : [];
}
