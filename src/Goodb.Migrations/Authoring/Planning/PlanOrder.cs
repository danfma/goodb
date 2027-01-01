namespace Goodb.Migrations.Authoring.Planning;

/// <summary>What a plan leaves for a later migration, where one cannot hold it all.</summary>
/// <param name="ExternalReadersWait">Whether what reads an external view over a table waits for the view (099).</param>
/// <param name="ExternalKeysWait">Whether the new key of an external entity waits for what reads the one before, and a kept entity for what it cannot take over the new one (#287).</param>
internal readonly record struct PlanOrder(bool ExternalReadersWait, bool ExternalKeysWait);
