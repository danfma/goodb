using System.Collections.Concurrent;
using Goodb.Abstractions.Mapping;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The label of an entry of the module <c>atomics</c> (070).</summary>
public readonly record struct Label(string Text);

/// <summary>
/// Fails to read a label that starts with <c>unreadable</c> and to write one that starts with <c>unwritable</c>, and does what a test asked for when it reads one that the
/// test named.
/// </summary>
public sealed class LabelConverter : IDatabaseConverter<Label, string>
{
    public static ConcurrentDictionary<string, Action> OnRead { get; } = new();

    public static Label FromDatabase(string value)
    {
        if (value.StartsWith("unreadable", StringComparison.Ordinal))
        {
            throw new FormatException("The label cannot be read.");
        }

        if (OnRead.TryRemove(value, out var act))
        {
            act();
        }

        return new Label(value);
    }

    public static string ToDatabase(Label value) =>
        value.Text.StartsWith("unwritable", StringComparison.Ordinal)
            ? throw new FormatException("The label cannot be written.")
            : value.Text;
}
