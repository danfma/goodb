using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>What the messages of <c>ORM703</c> say of <c>@pure</c> (111).</summary>
internal static class PureAdvice
{
    /// <summary>What is added to a message, which is nothing where <c>@pure</c> would not help.</summary>
    /// <param name="functions">The functions of the database that would have it.</param>
    public static string For(IReadOnlyList<string> functions) =>
        functions.Count switch
        {
            0 => string.Empty,
            1 =>
                $"; or write '@pure' before 'function {functions[0]}', if it gives the same for the same arguments",
            _ =>
                $"; or write '@pure' before {string.Join(" and ", functions.Select(x => $"'function {x}'"))}, if they give the same for the same arguments",
        };
}
