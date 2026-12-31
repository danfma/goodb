namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// When a database is asked for row level security under the materialized views that are there (099), which decides what is
/// left to do where there is some.
/// </summary>
internal enum RowSecurityAsked
{
    /// <summary>At the end of a transaction, which takes everything back.</summary>
    InTransaction,

    /// <summary>Before the first statement of a migration without a transaction.</summary>
    BeforeItsStatements,

    /// <summary>After the last statement of a migration without a transaction: what ran stays.</summary>
    AfterItsStatements,

    /// <summary>By <c>EnsureCreated</c>, which changes no view that is there.</summary>
    ByEnsureCreated,
}
