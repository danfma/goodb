namespace Goodb.Migrations.Authoring.Writing;

/// <summary>Statements that open a migration, and the module of a name that comes after them without one.</summary>
/// <param name="Text">Their text; empty where there are none.</param>
/// <param name="Module">The module that they end in, or null where they enter none.</param>
internal sealed record WrittenStatements(string Text, string? Module)
{
    public static WrittenStatements None { get; } = new(string.Empty, Module: null);
}
