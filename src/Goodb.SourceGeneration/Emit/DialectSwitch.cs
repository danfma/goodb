using System;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Writes the SQL of a statement into generated code, fixed at build time: a constant where the project has one database,
/// and otherwise the member of <see cref="SqlTexts"/> that has the text of each (095).
/// </summary>
internal static class DialectSwitch
{
    private const string DialectIdType = "global::Goodb.Abstractions.Providers.DialectId";

    /// <summary>Writes an expression that gives the rendered <paramref name="statement"/>.</summary>
    public static void WriteStatementArg(
        SourceWriter writer,
        string indent,
        string subject,
        SqlStatement statement,
        string trailing,
        bool isAdmitted = false
    ) =>
        WriteSwitchArg(
            writer,
            indent,
            subject,
            r => r.Render(statement),
            trailing,
            isAdmitted: isAdmitted
        );

    /// <summary>
    /// Writes an expression that gives the SQL of the database of <paramref name="subject"/>, made by
    /// <paramref name="render"/>, and refuses one that the project does not have.
    /// </summary>
    public static void WriteSwitchArg(
        SourceWriter writer,
        string indent,
        string subject,
        Func<ISqlDialectRenderer, string> render,
        string trailing,
        string lead = "",
        bool isAdmitted = false
    )
    {
        if (writer.Renderers is [var only])
        {
            WriteOnly(writer, indent, subject, only, render(only), trailing, lead, isAdmitted);

            return;
        }

        var texts = writer.Texts!;
        var text = texts.AddText(writer.Unit, render);
        writer.Line($"{indent}{lead}{texts.Of(subject)}.{text}{trailing}");
    }

    /// <summary>The arm of a switch over dialects that refuses a database without SQL.</summary>
    public static string DefaultArm(string subject) =>
        $"_ => throw new global::System.NotSupportedException(\"Goodb: no SQL variant for dialect \" + {subject} + \".\"),";

    /// <summary>
    /// What stands in front of the SQL of a project of one database: another database is refused, and the SQL itself
    /// is a constant (095).
    /// </summary>
    /// <param name="only">The renderer of the one database.</param>
    /// <param name="subject">The expression that gives the database asked for.</param>
    public static string RefusalOfAnother(ISqlDialectRenderer only, string subject) =>
        $"{subject} != {DialectIdType}.{only.EnumMember} "
        + "? throw new global::System.NotSupportedException("
        + $"\"Goodb: the schema runs on {TargetDatabases.NameOf(only)} alone (GoodbDatabases), and has no SQL for \" + {subject} + \".\") :";

    private static void WriteOnly(
        SourceWriter writer,
        string indent,
        string subject,
        ISqlDialectRenderer only,
        string sql,
        string trailing,
        string lead,
        bool isAdmitted
    )
    {
        // A unit has refused every other database before its first statement.
        var before = lead + (isAdmitted ? "" : RefusalOfAnother(only, subject));

        if (before.Length > 0)
        {
            writer.Line(indent + before);
        }

        writer.RawArg(indent, sql, trailing);
    }
}
