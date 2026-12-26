namespace Goodb.UserTypes.Domain;

/// <summary>What a query fills through 'into'.</summary>
public sealed record MemberCard(Email Email, Priority? Priority, BossCard? Boss);

public sealed record BossCard(Email Email);
