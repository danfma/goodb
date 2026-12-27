using System.Text.RegularExpressions;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>The names of members in the text that a constraint or an index is compared by.</summary>
internal static class MemberWords
{
    /// <summary>The text with every whole word that is <paramref name="member"/> as the new name.</summary>
    public static string Renaming(string text, string member, string renamed) =>
        Regex.Replace(text, $@"(?<!\w){Regex.Escape(member)}(?!\w)", _ => renamed);
}
