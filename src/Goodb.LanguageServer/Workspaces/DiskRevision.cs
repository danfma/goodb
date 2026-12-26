namespace Goodb.LanguageServer.Workspaces;

/// <summary>Which look at the disk a state is of. A file of a project may be another in the next one.</summary>
internal readonly record struct DiskRevision
{
    public static readonly DiskRevision First = new(1);

    private DiskRevision(int number) => Number = number;

    public int Number { get; }

    public DiskRevision Next() => new(Number + 1);
}
