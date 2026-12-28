namespace Goodb.PostgreSql;

/// <summary>
/// Marker embedded in the PostgreSQL server-side failure of <c>on conflict (…) keep</c> over a list (080 FR-019,
/// FR-021) so an absent or policy-hidden row aborts the batch's implicit transaction in the same round trip.
/// </summary>
internal static class KeptRowMissingMarker
{
    public const string Value = "goodb-kept-row-missing";

    public const string Message =
        "Goodb: 'on conflict … keep' neither inserted nor found every row.";
}
