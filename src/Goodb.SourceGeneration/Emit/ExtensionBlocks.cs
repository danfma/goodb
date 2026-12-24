using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// Writes unit methods inside C# 14 <c>extension</c> blocks, one per name the session has in them
/// (see <see cref="Naming.SessionReceiver"/>).
/// </summary>
internal static class ExtensionBlocks
{
    private const string Session = "global::Goodb.Abstractions.Sessions.ISession";

    public static void Write(
        SourceWriter writer,
        IEnumerable<(string Receiver, string Body)> methods
    )
    {
        foreach (var block in methods.GroupBy(x => x.Receiver))
        {
            writer.Open($"extension({Session} {block.Key})");

            foreach (var line in block.SelectMany(x => x.Body.Split('\n')))
            {
                writer.Line(line);
            }

            writer.Close();
        }
    }
}
