namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// What a column is in the primary key of its table, in the order in which a comparison between two columns of different
/// types keeps them as they are (044): the index of the key serves the whole key, and may not serve one of its parts.
/// </summary>
internal enum KeyStanding
{
    None,
    Part,
    Whole,
}
