using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Goodb.Language.Tests;

/// <summary>
/// What a parsed model says, written out without where it says it, so that two texts of one schema can be compared.
/// </summary>
internal static class ModelText
{
    public static string Of(object? model)
    {
        var text = new StringBuilder();
        Write(model, text, withWrittenText: true);

        return text.ToString();
    }

    /// <summary>
    /// The same without what keeps the text as it was written, a view and a condition, for two texts whose items end in
    /// another way.
    /// </summary>
    public static string OfMeaning(object? model)
    {
        var text = new StringBuilder();
        Write(model, text, withWrittenText: false);

        return text.ToString();
    }

    private static void Write(object? value, StringBuilder text, bool withWrittenText)
    {
        switch (value)
        {
            case null:
                text.Append("null");
                break;
            case string written:
                text.Append('"').Append(written).Append('"');
                break;
            case IEnumerable items:
                text.Append('[');

                foreach (var item in items)
                {
                    Write(item, text, withWrittenText);
                    text.Append(',');
                }

                text.Append(']');
                break;
            default:
                WriteObject(value, text, withWrittenText);
                break;
        }
    }

    private static void WriteObject(object value, StringBuilder text, bool withWrittenText)
    {
        var type = value.GetType();

        if (type.IsPrimitive || type.IsEnum || value is decimal)
        {
            text.Append(value);

            return;
        }

        text.Append(type.Name).Append('{');

        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(x => x.GetIndexParameters().Length == 0 && !SaysWhere(x))
            .Where(x => withWrittenText || !IsWrittenText(x))
            .OrderBy(x => x.Name, System.StringComparer.Ordinal);

        foreach (var property in properties)
        {
            var held = property.GetValue(value);

            // What a value gives as itself, as an expression without parentheses does, says nothing more.
            if (ReferenceEquals(held, value))
            {
                continue;
            }

            text.Append(property.Name).Append('=');
            Write(held, text, withWrittenText);
            text.Append(';');
        }

        text.Append('}');
    }

    private static bool SaysWhere(PropertyInfo property) =>
        property.Name.Contains("Location", System.StringComparison.Ordinal)
        || property.PropertyType.Name is "LocationInfo" or "Diagnostics";

    private static bool IsWrittenText(PropertyInfo property) =>
        property.Name is "ViewText" or "ConditionText" or "OnText";
}
