using System.Collections.Generic;
using System.Linq;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>
/// What stands between an opening line and a closing one, indented. It tells what it holds the columns of every block
/// around it, which is what decides where a long line wraps (038).
/// </summary>
/// <param name="Opening">The line that the block starts with.</param>
/// <param name="Body">What it holds.</param>
/// <param name="Closing">The line that it ends with.</param>
internal sealed record IndentedBlock(
    string Opening,
    IReadOnlyList<IWrittenLines> Body,
    string Closing = "}"
) : IWrittenLines
{
    private const string Step = "  ";

    public IEnumerable<string> Lines(int indent) =>
        Body.SelectMany(x => x.Lines(indent + Step.Length))
            .Select(x => Step + x)
            .Prepend(Opening)
            .Append(Closing);
}
