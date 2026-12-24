using System.Linq;
using System.Text;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// A pattern of <c>like</c> (025 FR-010): <c>%</c> is any run, <c>_</c> one character, and a backslash makes one of
/// these, or a backslash, stand for itself. Each database has the pattern in its own notation.
/// </summary>
internal readonly record struct LikePattern
{
    private LikePattern(string like, string glob)
    {
        Like = like;
        Glob = glob;
    }

    /// <summary>For <c>LIKE</c> with the escape <c>\</c>.</summary>
    public string Like { get; }

    /// <summary>For SQLite's <c>GLOB</c>, which has no escape and brackets what it would otherwise read.</summary>
    public string Glob { get; }

    /// <summary>Reads a pattern, or says why it is none.</summary>
    public static bool TryParse(string text, out LikePattern pattern, out string problem)
    {
        pattern = default;
        problem = string.Empty;

        if (text.Any(char.IsControl))
        {
            problem = "a pattern of 'like' holds no control character; use 'Contains'";
            return false;
        }

        var glob = new StringBuilder();

        for (var i = 0; i < text.Length; i++)
        {
            var written = text[i];

            if (written is '%' or '_')
            {
                glob.Append(written == '%' ? '*' : '?');
                continue;
            }

            if (written == '\\')
            {
                if (i + 1 == text.Length || text[i + 1] is not ('%' or '_' or '\\'))
                {
                    problem = @"in a pattern of 'like', '\' is followed by '%', '_' or '\'";
                    return false;
                }

                written = text[++i];
            }

            glob.Append(written is '*' or '?' or '[' ? "[" + written + "]" : written.ToString());
        }

        pattern = new LikePattern(text, glob.ToString());

        return true;
    }
}
