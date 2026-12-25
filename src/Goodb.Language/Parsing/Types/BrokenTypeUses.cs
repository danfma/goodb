namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// What one file names that a broken alias leaves without a type (035): each use is recorded, so that what lacks it is
/// known to.
/// </summary>
internal sealed class BrokenTypeUses
{
    // Scalars whose base is a broken alias: what has one is as short of its type as what names the alias.
    private readonly HashSet<string> _scalars = new(System.StringComparer.Ordinal);

    /// <summary>How many uses there are so far.</summary>
    public int Count { get; private set; }

    public void Record() => Count++;

    public void RecordIfBroken(AliasMeaning meaning)
    {
        if (meaning is AliasMeaning.Broken)
        {
            Record();
        }
    }

    public void DeclareBrokenScalar(string name) => _scalars.Add(name);

    public void RecordIfBrokenScalar(string type)
    {
        if (_scalars.Contains(type))
        {
            Record();
        }
    }
}
