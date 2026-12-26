namespace Goodb.LanguageServer.Projects;

/// <summary>
/// What a read of a saved file came to. One that is not there and one that cannot be read are told apart: the second may
/// be one that another program is writing.
/// </summary>
internal sealed record SavedFile
{
    private SavedFile(string? text, bool isUnreadable)
    {
        Text = text;
        IsUnreadable = isUnreadable;
    }

    /// <summary>The text of the file; <see langword="null"/> when it was not read.</summary>
    public string? Text { get; }

    public bool IsUnreadable { get; }

    public static SavedFile Absent { get; } = new(null, isUnreadable: false);

    public static SavedFile Unreadable { get; } = new(null, isUnreadable: true);

    public static SavedFile Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SavedFile(text, isUnreadable: false);
    }
}
