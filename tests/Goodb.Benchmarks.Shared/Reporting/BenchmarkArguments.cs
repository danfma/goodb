namespace Goodb.Benchmarks.Reporting;

/// <summary>Parses BenchmarkDotNet command-line switches shared by both benchmark hosts.</summary>
public static class BenchmarkArguments
{
    public static bool IsListing(IReadOnlyList<string> arguments)
    {
        foreach (var argument in arguments)
        {
            if (argument is "--list" or "--help" or "-h")
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasJob(IReadOnlyList<string> arguments)
    {
        foreach (var argument in arguments)
        {
            if (
                string.Equals(argument, "--job", StringComparison.OrdinalIgnoreCase)
                || string.Equals(argument, "-j", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith("--job=", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith("-j=", StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsDryJob(IReadOnlyList<string> arguments)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];

            if (
                string.Equals(argument, "--job=dry", StringComparison.OrdinalIgnoreCase)
                || string.Equals(argument, "-j=dry", StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }

            if (
                i + 1 < arguments.Count
                && (
                    string.Equals(argument, "--job", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(argument, "-j", StringComparison.OrdinalIgnoreCase)
                )
                && string.Equals(arguments[i + 1], "dry", StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }
}
