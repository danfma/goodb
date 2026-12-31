using System.Collections.Generic;
using Goodb.Abstractions.Providers;

namespace Goodb.Abstractions.Entities;

/// <summary>What creates a view of the schema (099).</summary>
public interface IViewBinding
{
    /// <summary>The views that this one reads, which are created before it.</summary>
    IReadOnlyList<IViewBinding> ReadsViews { get; }

    /// <summary>
    /// The DDL that creates the view, for a database that does not have it. That of one that keeps its rows ends with its
    /// indexes, and may begin with what refuses it over a table with row level security.
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The DDL.</returns>
    /// <exception cref="System.NotSupportedException">The schema does not run on that database.</exception>
    string CreateViewSql(DialectId dialect);

    /// <summary>The query that returns a row when the database has the view.</summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The query.</returns>
    string ViewExistsSql(DialectId dialect);

    /// <summary>
    /// What refuses the view where it is there and keeps the rows of a table with row level security; empty when nothing has
    /// to be asked.
    /// </summary>
    /// <param name="dialect">The target dialect.</param>
    /// <returns>The statement, or an empty text.</returns>
    string RefuseRowSecuritySql(DialectId dialect) => string.Empty;
}
