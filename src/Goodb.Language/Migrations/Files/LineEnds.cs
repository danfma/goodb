namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>
/// The line ends of a file are those of the checkout, which Git may change. Where two files are compared, a CRLF is a LF.
/// </summary>
internal static class LineEnds
{
    public static string AsLineFeeds(string text) => text.Replace("\r\n", "\n");
}
