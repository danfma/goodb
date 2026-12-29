using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Writes what a generated method does where a command had to write a row and wrote none, as under a trigger of the
/// database that suppresses it: the transaction of the session is not to be committed, and the call fails (070).
/// </summary>
internal static class MissingRowWriter
{
    public static void Write(SourceWriter writer, string missing, string message)
    {
        writer.Open($"if ({missing})");
        writer.Line($"{UnitWriter.SessionName}.ForbidCommit();");
        writer.Line($"throw new global::System.InvalidOperationException(\"{message}\");");
        writer.Close();
    }

    /// <summary>The failure of an insert whose count nobody sees (081).</summary>
    public static void WriteUnseen(SourceWriter writer, string rows, PlannedCommand insert) =>
        Write(
            writer,
            $"{rows} == 0",
            $"Goodb: the insert into '{insert.Command.RootEntity}' wrote no row."
        );
}
