namespace Goodb.UserTypes.Domain;

/// <summary>A class type: it compares by value, as the address of a member has to.</summary>
public sealed record Email
{
    private Email(string value) => Value = value;

    public string Value { get; }

    public static Email From(string value) =>
        value.Contains('@')
            ? new Email(value)
            : throw new FormatException($"'{value}' is no e-mail address.");

    public override string ToString() => Value;
}

public readonly record struct MemberId
{
    private MemberId(Guid value) => Value = value;

    public Guid Value { get; }

    public static MemberId From(Guid value) => new(value);
}

public readonly record struct TicketNumber
{
    private TicketNumber(int value) => Value = value;

    public int Value { get; }

    public static TicketNumber From(int value) => new(value);
}

public readonly record struct Priority
{
    private Priority(int value) => Value = value;

    public int Value { get; }

    public static Priority From(int value) => new(value);
}

public readonly record struct Visit
{
    private Visit(DateTime at) => At = at;

    public DateTime At { get; }

    public static Visit From(DateTime at) => new(at);
}

public enum TicketState
{
    Open,
    Closed,
}
