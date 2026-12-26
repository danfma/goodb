namespace Goodb.LanguageServer.Workspaces;

/// <summary>Which of the states of something a state of the workspace is of. It only goes up.</summary>
internal readonly record struct Revision
{
    public static readonly Revision First = new(1);

    private Revision(int number) => Number = number;

    public int Number { get; }

    public Revision Next() => new(Number + 1);
}
