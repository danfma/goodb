namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>Why a function is not called in a place (<c>ORM374</c>).</summary>
internal static class ReasonsOfNoCall
{
    /// <summary>Of a definition that the database computes again when it wants (042).</summary>
    public const string MayChange =
        "the database asks there for what the declaration of a function does not say, that it gives the same result every time";

    /// <summary>Of a function of the language in a rule of an entity (105).</summary>
    public const string ReadsMembersAsTheyAre =
        "a rule of an entity compares its members as they are, and computes nothing of a text or of a map";

    /// <summary>Of a view, for a function that is written in GoodbQL (103).</summary>
    public const string ViewKeepsNoBody =
        "its body is written in GoodbQL, and a change of it would change the view with no migration that says so; write the expression in the view";
}
