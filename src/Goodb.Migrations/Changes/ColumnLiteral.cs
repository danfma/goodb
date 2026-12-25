namespace Goodb.Migrations.Changes;

/// <summary>A literal of SQL for a column, as the default of one holds it.</summary>
internal readonly record struct ColumnLiteral
{
    private ColumnLiteral(string value) => Value = value;

    public string Value { get; }

    public static ColumnLiteral From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return new ColumnLiteral(value);
    }

    /// <summary>The literal that a column of the IR holds, or <see langword="null"/> for one without.</summary>
    public static ColumnLiteral? OrNone(string? value) => value is null ? null : From(value);

    public static implicit operator string(ColumnLiteral self) => self.Value;
}
