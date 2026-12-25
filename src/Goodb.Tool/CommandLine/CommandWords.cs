using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.Tool.CommandLine;

/// <summary>
/// Tells an unknown command apart before the command line is parsed, which answers one with the help and exit code 0.
/// </summary>
internal static class CommandWords
{
    private static readonly string[] HelpOptions = ["-h", "--help", "--version"];

    public static bool Recognizes(IReadOnlyList<string> args, IReadOnlyList<string> commands)
    {
        if (args.Count == 0 || HelpOptions.Contains(args[0]))
        {
            return true;
        }

        var words = args.TakeWhile(x => !x.StartsWith('-')).ToList();
        var asksForHelp = args.Any(HelpOptions.Contains);

        return commands.Any(command =>
        {
            var parts = command.Split(' ');

            // A command may be followed by a stray word, which the parser refuses by name.
            return words.Count >= parts.Length
                    && words.Take(parts.Length).SequenceEqual(parts, StringComparer.Ordinal)
                || asksForHelp
                    && words.Count > 0
                    && parts.Take(words.Count).SequenceEqual(words, StringComparer.Ordinal);
        });
    }
}
