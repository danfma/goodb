using Goodb.Abstractions.Mapping;

namespace Goodb.UserTypes.Persistence;

/// <summary>A type that is its own converter.</summary>
public sealed record TicketCode(string Value) : IDatabaseConverter<TicketCode, string>
{
    public static TicketCode FromDatabase(string value) => new(value);

    public static string ToDatabase(TicketCode value) => value.Value;
}
