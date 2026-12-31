using System;
using System.Globalization;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>A name that nothing in scope has, for what a unit does not name itself.</summary>
internal static class FreeName
{
    /// <summary><paramref name="word"/>, or the first of <c>word2</c>, <c>word3</c>, … that is not taken.</summary>
    public static string Like(string word, Func<string, bool> isTaken)
    {
        var name = word;

        for (var i = 2; isTaken(name); i++)
        {
            name = word + i.ToString(CultureInfo.InvariantCulture);
        }

        return name;
    }
}
