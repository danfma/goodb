namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// What one file leaves without a type, by naming a broken alias (035) or by asking for a collection of values that
/// cannot be (037): each use is recorded, so that what lacks it is known to.
/// </summary>
internal sealed class BrokenTypeUses
{
    // Scalars whose base is a broken alias, or that have two bases (131): what has one is as short of its type as what
    // names the alias.
    private readonly HashSet<string> _scalars = new(System.StringComparer.Ordinal);

    /// <summary>How many uses there are so far.</summary>
    public int Count { get; private set; }

    /// <summary>What a written type name means, with its use recorded when it is a broken alias.</summary>
    public AliasMeaning ResolveRecording(ModuleNames names, string written)
    {
        var meaning = names.Resolve(written);

        if (meaning is AliasMeaning.Broken)
        {
            Record();
        }

        return meaning;
    }

    public void DeclareBrokenScalar(string name) => _scalars.Add(name);

    public void RecordIfBrokenScalar(string type)
    {
        if (_scalars.Contains(type))
        {
            Record();
        }
    }

    /// <summary>Records a member that was left out because its collection of values was refused.</summary>
    public void RecordRefusedCollection() => Record();

    private void Record() => Count++;
}
