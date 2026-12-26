using System;
using System.Globalization;
using System.Text;
using Goodb.Abstractions.Providers;

namespace Goodb.Core.Persistence.Logging;

/// <summary>What the log says of the parameters of one statement: each placeholder, with its value or without.</summary>
internal sealed class BoundParameters(DialectId dialect, bool withValues)
{
    private readonly string _placeholder = dialect == DialectId.PostgreSql ? "$" : "@p";
    private readonly StringBuilder _text = new();

    public void Clear() => _text.Clear();

    /// <summary>Notes a parameter. <paramref name="textOf"/> is asked for only when values are written.</summary>
    public void Add<T>(int index, T value, Func<T, string> textOf)
    {
        if (_text.Length > 0)
        {
            _text.Append(", ");
        }

        _text.Append(_placeholder).Append(index.ToString(CultureInfo.InvariantCulture)).Append('=');
        _text.Append(withValues ? Read(value, textOf) : "?");
    }

    public override string ToString() => _text.ToString();

    // A value that cannot be written must not fail the statement that it is part of.
    private static string Read<T>(T value, Func<T, string> textOf)
    {
        try
        {
            return textOf(value);
        }
        catch (Exception)
        {
            return "(unreadable)";
        }
    }
}
