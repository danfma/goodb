namespace Goodb.LanguageServer.Storage;

/// <summary>The comments of a file of MSBuild, which is searched and not parsed.</summary>
internal static class XmlComments
{
    private const string Start = "<!--";
    private const string End = "-->";

    public static string RemovedFrom(string text)
    {
        var parts = text.Split(Start);

        return parts[0]
            + string.Concat(parts[1..].Select(x => x.Split(End, 2).ElementAtOrDefault(1)));
    }
}
