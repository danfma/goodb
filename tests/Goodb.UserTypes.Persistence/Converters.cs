using Goodb.Abstractions.Mapping;
using Goodb.UserTypes.Domain;

namespace Goodb.UserTypes.Persistence;

public sealed class EmailConverter : IDatabaseConverter<Email, string>
{
    public static Email FromDatabase(string value) => Email.From(value);

    public static string ToDatabase(Email value) => value.Value;
}

public sealed class MemberIdConverter : IDatabaseConverter<MemberId, Guid>
{
    public static MemberId FromDatabase(Guid value) => MemberId.From(value);

    public static Guid ToDatabase(MemberId value) => value.Value;
}

public sealed class TicketNumberConverter : IDatabaseConverter<TicketNumber, int>
{
    public static TicketNumber FromDatabase(int value) => TicketNumber.From(value);

    public static int ToDatabase(TicketNumber value) => value.Value;
}

public sealed class PriorityConverter : IDatabaseConverter<Priority, int>
{
    public static Priority FromDatabase(int value) => Priority.From(value);

    public static int ToDatabase(Priority value) => value.Value;
}

public sealed class VisitConverter : IDatabaseConverter<Visit, DateTime>
{
    public static Visit FromDatabase(DateTime value) => Visit.From(value);

    public static DateTime ToDatabase(Visit value) => value.At;
}

/// <summary>A user's enum over a scalar whose <c>@one_of</c> names the stored words.</summary>
public sealed class TicketStateConverter : IDatabaseConverter<TicketState, string>
{
    public static TicketState FromDatabase(string value) =>
        value switch
        {
            "open" => TicketState.Open,
            "closed" => TicketState.Closed,
            _ => throw new FormatException($"'{value}' is no state of a ticket."),
        };

    public static string ToDatabase(TicketState value) =>
        value switch
        {
            TicketState.Open => "open",
            TicketState.Closed => "closed",
            _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
        };
}

public sealed class DigestConverter : IDatabaseConverter<Digest, byte[]>
{
    public static Digest FromDatabase(byte[] value) => Digest.From(value);

    public static byte[] ToDatabase(Digest value) => value.ToBytes();
}

public sealed class UserIdConverter : IDatabaseConverter<UserId, long>
{
    public static UserId FromDatabase(long value) => UserId.From(value);

    public static long ToDatabase(UserId value) => value.Number;
}

public sealed class HandleConverter : IDatabaseConverter<Handle, string>
{
    public static Handle FromDatabase(string value) => Handle.From(value);

    public static string ToDatabase(Handle value) => value.Value;
}

public sealed class TokenIdConverter : IDatabaseConverter<TokenId, Guid>
{
    public static TokenId FromDatabase(Guid value) => TokenId.From(value);

    public static Guid ToDatabase(TokenId value) => value.Value;
}

public sealed class DeadlineConverter : IDatabaseConverter<Deadline, DateTime>
{
    public static Deadline FromDatabase(DateTime value) => Deadline.From(value);

    public static DateTime ToDatabase(Deadline value) => value.At;
}
