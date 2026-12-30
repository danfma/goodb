using System;
using System.Collections.Generic;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A reference by each kind of key that an entity keeps and brings back, alone or with the entity (086).
/// </summary>
public sealed record KeptReferenceCase(
    string Target,
    string Key,
    string Columns,
    string TargetColumns,
    string TargetRow,
    string Held,
    string Change,
    string Back
)
{
    public string Schema =>
        $"create module school; create entity Room {{ {Target} }} "
        + $"create entity Stay {{ id: Int @primary; tenant_id: Int; room: Room? by ({Key}); }}";
}

/// <summary>Every case, of a member and of its entity.</summary>
public static class KeptReferenceCases
{
    private static readonly (
        string Target,
        string Key,
        string Columns,
        string TargetColumns,
        string TargetRow,
        string Held
    )[] References =
    [
        ("id: Int @primary; code: Int @unique;", "code", "room_code", "id, code", "1, 7", "7"),
        (
            "tenant_id: Int; id: Int; code: Int @unique; rules { primary(tenant_id, id); }",
            "code",
            "room_code",
            "tenant_id, id, code",
            "1, 1, 7",
            "7"
        ),
        (
            "id: Int @primary; tenant_id: Int; code: Int; rules { unique(tenant_id, code); }",
            "tenant_id shared, code",
            "room_code",
            "id, tenant_id, code",
            "1, 1, 7",
            "7"
        ),
        (
            "id: Int @primary; a: Int; b: Int; rules { unique(a, b); }",
            "a, b",
            "room_a, room_b",
            "id, a, b",
            "1, 7, 8",
            "7, 8"
        ),
    ];

    public static IEnumerable<Func<KeptReferenceCase>> All()
    {
        foreach (var x in References)
        {
            yield return () =>
                new(
                    x.Target,
                    x.Key,
                    x.Columns,
                    x.TargetColumns,
                    x.TargetRow,
                    x.Held,
                    "alter entity Stay { keep room; }",
                    $"alter entity Stay {{ restore room: Room? by ({x.Key}); }}"
                );

            yield return () =>
                new(
                    x.Target,
                    x.Key,
                    x.Columns,
                    x.TargetColumns,
                    x.TargetRow,
                    x.Held,
                    "keep entity Stay;",
                    "restore entity Stay;"
                );
        }
    }
}
