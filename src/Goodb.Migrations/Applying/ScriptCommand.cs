using System.Globalization;
using System.Text;

namespace Goodb.Migrations.Applying;

/// <summary>The <c>goodb migration script</c> that a message tells the person to run, with the options they gave.</summary>
/// <param name="Provider">The name of the database.</param>
/// <param name="HistorySchema">The schema of its history.</param>
/// <param name="MigrationsDirectory">The directory as it was named, or null for the default one.</param>
internal sealed record ScriptCommand(
    string Provider,
    HistorySchema HistorySchema,
    string? MigrationsDirectory
)
{
    private const string Plain = "_-./\\:";

    /// <param name="first">The number of the first migration.</param>
    /// <param name="last">The number of the last migration.</param>
    /// <param name="drops">Whether one of them drops something.</param>
    public string For(int first, int last, bool drops)
    {
        var command = new StringBuilder("goodb migration script");
        command.Append(CultureInfo.InvariantCulture, $" --provider {Provider}");
        command.Append(CultureInfo.InvariantCulture, $" --from {first} --to {last}");

        if (drops)
        {
            command.Append(" --allow-destructive");
        }

        if (HistorySchema != HistorySchema.Default)
        {
            command.Append(" --history-schema ").Append(Quoted(HistorySchema.Name));
        }

        if (MigrationsDirectory is not null)
        {
            command.Append(" --migrations-dir ").Append(Quoted(MigrationsDirectory));
        }

        return command.ToString();
    }

    /// <summary>The value as a shell takes it for one argument.</summary>
    public static string Quoted(string value)
    {
        if (value.All(x => char.IsLetterOrDigit(x) || Plain.Contains(x)))
        {
            return value;
        }

        var escaped = value.Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`");

        return $"\"{escaped}\"";
    }
}
