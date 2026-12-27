using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Providers;

/// <summary>A statement of a batch of which only the changed rows are counted.</summary>
internal sealed class CountStatement(PreparedStatement statement) : BatchedStatement(statement)
{
    public override bool ReadsRow => false;
}
