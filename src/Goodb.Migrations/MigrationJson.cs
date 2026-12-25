using System.Text.Json;
using System.Text.Json.Serialization;
using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations;

/// <summary>
/// System.Text.Json source-generated context for migration artifacts (Feature 014). Source generation
/// keeps (de)serialization reflection-free and trim/AOT-clean, and canonical options (no indentation,
/// declaration-order properties) keep artifact content deterministic across machines (SC-007).
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true
)]
[JsonSerializable(typeof(Migration))]
[JsonSerializable(typeof(MigrationPayload))]
[JsonSerializable(typeof(SchemaSnapshot))]
[JsonSerializable(typeof(MigrationOperation))]
internal sealed partial class MigrationJsonContext : JsonSerializerContext
{
    /// <summary>
    /// Pretty options for the on-disk artifact (human-reviewable in PRs). A file that lacks a member, or has a null
    /// where the model takes none, is refused.
    /// </summary>
    public static MigrationJsonContext Pretty { get; } =
        new(
            new JsonSerializerOptions
            {
                WriteIndented = true,
                RespectNullableAnnotations = true,
                RespectRequiredConstructorParameters = true,
            }
        );

    /// <summary>Compact, stable options used only to compute the content hash (determinism).</summary>
    public static MigrationJsonContext Canonical { get; } =
        new(new JsonSerializerOptions { WriteIndented = false });
}
