using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 086 (Part 2): generated typed key structs (<c>&lt;Entity&gt;Key</c> for every PK including single-part,
/// <c>&lt;Entity&gt;By&lt;Parts&gt;</c> for alternate unconditional uniques, <c>&lt;Entity&gt;Key</c> when a unique
/// holds the whole PK), entity reference key properties, zero-boxing <c>GetAsync</c> inference, compile-time refusal
/// of raw values and mismatched key types, AOT-clean <c>System.Text.Json</c> converters, and <c>ORM632</c> collisions.
/// </summary>
public sealed class TypedEntityKeyTests
{
    private static readonly JsonSerializerOptions CamelCaseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions SnakeCaseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly JsonSerializerOptions CaseInsensitiveOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions WriteAsStringOptions = new()
    {
        NumberHandling = JsonNumberHandling.WriteAsString,
    };

    private static readonly JsonSerializerOptions WebWriteAsStringOptions = new(
        JsonSerializerOptions.Web
    )
    {
        NumberHandling =
            JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString,
    };

    private static readonly JsonSerializerOptions NamedFloatingPointOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private const string BillingJsonSchema = """
        module billing;

        scalar UserId extending Uuid @csharp("Domain.UserId", converter: "Domain.UserIdConverter");

        entity Customer {
          id: UserId @primary;
          tenant_id: Uuid;
          code: String;
          label: String;

          rules {
            unique(tenant_id, code);
          }
        }

        entity Item {
          id: Int @primary;
          sku: String @unique;
        }
        """;

    private const string BillingJsonDomain = """
        using System;
        using Goodb.Abstractions.Mapping;

        namespace Domain
        {
            public readonly record struct UserId(Guid Value);

            public sealed class UserIdConverter : IDatabaseConverter<UserId, Guid>
            {
                public static Guid ToDatabase(UserId value) => value.Value;
                public static UserId FromDatabase(Guid value) => new(value);
            }
        }
        """;

    private const string SchoolSchema = """
        module school;

        entity Student {
          id: Uuid @primary;
          tenant_id: Uuid;
          name: String;

          rules {
            unique(tenant_id, id);
          }
        }

        entity Room {
          id: Uuid @primary;
          tenant_id: Uuid;
          code: String;
          global_code: String @unique;
          name: String;

          rules {
            unique(tenant_id, code);
          }
        }

        entity Booking {
          id: Uuid @primary;
          tenant_id: Uuid;
          student: Student by (tenant_id shared, id);
          room: Room by (code, tenant_id shared);
          optional_room: Room? by (tenant_id shared, code);
          global_room: Room by (global_code);
        }

        entity Stay {
          id: Int @primary;
          room_code: String;
          room: Room by (global_code shared with room_code);
          backup_code: String?;
          backup: Room? by (global_code shared with backup_code);
        }

        entity KeylessRoom {
          code: String @unique;
          name: String;
        }

        entity KeylessNote {
          id: Int @primary;
          room: KeylessRoom? by (code);
        }

        entity ActiveOnly {
          id: Int @primary;
          code: String;
          active: Bool;

          rules {
            unique(code, where: active);
          }
        }

        query booking_with_room() {
          from b in Booking
          select b {
            id
            room: { code; name }
          }
        }
        """;

    [Test]
    public async Task Generates_primary_and_alternate_key_types_with_typed_entity_properties()
    {
        var result = Run(SchoolSchema);
        await Assert.That(result.Diagnostics).IsEmpty();

        var student = Source(result, ".Student.g.cs");
        var room = Source(result, ".Room.g.cs");
        var booking = Source(result, ".Booking.g.cs");
        var stay = Source(result, ".Stay.g.cs");
        var keylessRoom = Source(result, ".KeylessRoom.g.cs");
        var keylessNote = Source(result, ".KeylessNote.g.cs");
        var activeOnly = Source(result, ".ActiveOnly.g.cs");

        // Student: single-part PK emits StudentKey; unique(tenant_id, id) holds the whole PK so no StudentByTenantIdAndId.
        await Assert
            .That(student)
            .Contains(
                "public readonly record struct StudentKey(global::System.Guid Id) : global::Goodb.Abstractions.Entities.IEntityKey<Student>"
            );

        await Assert.That(student).DoesNotContain("StudentByTenantIdAndId");

        // Room: primary key + two alternate keys (global_code and (tenant_id, code)).
        await Assert
            .That(room)
            .Contains(
                "public readonly record struct RoomKey(global::System.Guid Id) : global::Goodb.Abstractions.Entities.IEntityKey<Room>"
            );

        await Assert
            .That(room)
            .Contains("public readonly record struct RoomByGlobalCode(string GlobalCode)");

        await Assert
            .That(room)
            .Contains(
                "public readonly record struct RoomByTenantIdAndCode(global::System.Guid TenantId, string Code)"
            );

        // Booking: typed key properties (no StudentId / RoomCode beside them); reversed by (code, tenant_id shared) resolves to RoomByTenantIdAndCode.
        await Assert.That(booking).Contains("public required StudentKey Student { get; init; }");

        await Assert
            .That(booking)
            .Contains("public required RoomByTenantIdAndCode Room { get; init; }");

        await Assert
            .That(booking)
            .Contains("public RoomByTenantIdAndCode? OptionalRoom { get; init; }");

        await Assert
            .That(booking)
            .Contains("public required RoomByGlobalCode GlobalRoom { get; init; }");

        await Assert.That(booking).DoesNotContain("StudentId");
        await Assert.That(booking).DoesNotContain("RoomCode");

        // All-shared Stay: both Room and Backup are typed key properties assembled from owner columns.
        await Assert.That(stay).Contains("public required RoomByGlobalCode Room { get; init; }");
        await Assert.That(stay).Contains("public RoomByGlobalCode? Backup { get; init; }");

        // Keyless entity with unique(code) gets KeylessRoomByCode (and no KeylessRoomKey).
        await Assert
            .That(keylessRoom)
            .Contains("public readonly record struct KeylessRoomByCode(string Code)");

        await Assert.That(keylessRoom).DoesNotContain("KeylessRoomKey");
        await Assert.That(keylessNote).Contains("public KeylessRoomByCode? Room { get; init; }");

        // Partial unique(code, where: active) does NOT emit an alternate key type.
        await Assert.That(activeOnly).DoesNotContain("ActiveOnlyByCode");
    }

    [Test]
    public async Task Entity_and_shaped_query_share_key_members_while_target_members_exist_only_on_shape()
    {
        const string validUse = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Goodb.Abstractions.Sessions;
            using Schema.School;

            public static class Probe
            {
                public static async Task Check(ISession session, Guid id)
                {
                    Student? s = await session.GetAsync(new StudentKey(id));
                    Booking? b = await session.GetAsync(new BookingKey(id));

                    if (b is not null)
                    {
                        string entityCode = b.Room.Code;
                        Guid entityTenant = b.Room.TenantId;
                        Guid studentId = b.Student.Id;
                        _ = (entityCode, entityTenant, studentId);
                    }

                    IReadOnlyList<BookingWithRoomResult> shaped = await session.BookingWithRoom();

                    foreach (var row in shaped)
                    {
                        string shapeCode = row.Room.Code;
                        string shapeName = row.Room.Name;
                        _ = (shapeCode, shapeName);
                    }
                }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(SchoolSchema, validUse);
        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();

        const string invalidTargetMemberOnEntity = """
            using Schema.School;

            public static class BadProbe
            {
                public static string ReadName(Booking booking) => booking.Room.Name;
            }
            """;

        var invalidErrors = GeneratedCodeCompilation.Errors(
            SchoolSchema,
            invalidTargetMemberOnEntity
        );

        await Assert.That(invalidErrors.Select(x => x.Id)).Contains("CS1061");
    }

    [Test]
    public async Task No_implicit_conversion_from_raw_values_or_other_entity_keys()
    {
        const string rawToKey = """
            using System;
            using Schema.School;

            public static class BadRaw
            {
                public static StudentKey FromGuid(Guid id) => id;
            }
            """;

        const string roomToStudent = """
            using Schema.School;

            public static class BadSwap
            {
                public static StudentKey Swap(RoomKey key) => key;
            }
            """;

        const string rawToGetAsync = """
            using System;
            using System.Threading.Tasks;
            using Goodb.Abstractions.Sessions;
            using Schema.School;

            public static class BadGet
            {
                public static Task<Student?> Load(ISession session, Guid id) =>
                    session.GetAsync(id).AsTask();
            }
            """;

        const string wrongKeyToProperty = """
            using System;
            using Schema.School;

            public static class BadInit
            {
                public static Booking Make(Guid id, Guid tenant, RoomKey room, RoomByTenantIdAndCode roomAlt, RoomByGlobalCode globalRoom) =>
                    new Booking
                    {
                        Id = id,
                        TenantId = tenant,
                        Student = room,
                        Room = roomAlt,
                        GlobalRoom = globalRoom,
                    };
            }
            """;

        await Assert
            .That(GeneratedCodeCompilation.Errors(SchoolSchema, rawToKey).Select(x => x.Id))
            .Contains("CS0029");

        await Assert
            .That(GeneratedCodeCompilation.Errors(SchoolSchema, roomToStudent).Select(x => x.Id))
            .Contains("CS0029");

        await Assert
            .That(GeneratedCodeCompilation.Errors(SchoolSchema, rawToGetAsync).Select(x => x.Id))
            .Contains("CS1503");

        await Assert
            .That(
                GeneratedCodeCompilation.Errors(SchoolSchema, wrongKeyToProperty).Select(x => x.Id)
            )
            .Contains("CS0029");
    }

    [Test]
    public async Task GetAsync_resolves_concrete_non_boxing_overload_in_namespace_and_generic_fallback_across_namespaces()
    {
        const string userCode = """
            using System;
            using System.Threading.Tasks;
            using Goodb.Abstractions.Entities;
            using Goodb.Abstractions.Sessions;

            namespace InNamespace
            {
                using Schema.School;

                public static class DirectCaller
                {
                    public static ValueTask<Student?> Load(ISession session, StudentKey key) =>
                        session.GetAsync(key);
                }
            }

            namespace CrossNamespace
            {
                public static class GenericCaller
                {
                    public static ValueTask<Schema.School.Student?> LoadDirect(
                        ISession session,
                        Schema.School.StudentKey key
                    ) => session.GetAsync(key);

                    public static ValueTask<TEntity?> LoadGeneric<TEntity>(
                        ISession session,
                        IEntityKey<TEntity> key
                    )
                        where TEntity : class => session.GetAsync(key);
                }
            }
            """;

        var compilation = Compile(SchoolSchema, userCode);

        var errors = compilation
            .GetDiagnostics()
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .ToList();

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();

        var tree = compilation.SyntaxTrees.First();
        var model = compilation.GetSemanticModel(tree);

        var calls = tree.GetRoot()
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Select(x => (IMethodSymbol?)model.GetSymbolInfo(x).Symbol)
            .ToList();

        await Assert.That(calls.Count).IsEqualTo(3);

        // In-namespace call resolves directly to generated non-boxing SchoolKeyExtensions.GetAsync(ISession, StudentKey).
        await Assert.That(calls[0]!.ContainingType.Name).IsEqualTo("SchoolKeyExtensions");
        await Assert.That(calls[0]!.IsGenericMethod).IsFalse();

        // Cross-namespace call without `using Schema.School;` resolves to SessionKeyExtensions.GetAsync<Student>.
        await Assert.That(calls[1]!.ContainingType.Name).IsEqualTo("SessionKeyExtensions");
        await Assert.That(calls[1]!.IsGenericMethod).IsTrue();

        // Generic helper resolves to SessionKeyExtensions.GetAsync<TEntity>.
        await Assert.That(calls[2]!.ContainingType.Name).IsEqualTo("SessionKeyExtensions");
    }

    [Test]
    public async Task Generated_json_converter_round_trips_single_part_scalar_keys_and_dictionary_keys()
    {
        var (assembly, ns) = EmitBillingJsonTypes();
        var itemKeyType = assembly.GetType($"{ns}.ItemKey", throwOnError: true)!;
        var itemBySkuType = assembly.GetType($"{ns}.ItemBySku", throwOnError: true)!;

        // Single-part int key serializes as JSON number scalar + dictionary property name.
        var itemKey = Activator.CreateInstance(itemKeyType, 42)!;
        var itemJson = JsonSerializer.Serialize(itemKey, itemKeyType);
        await Assert.That(itemJson).IsEqualTo("42");
        await Assert.That(JsonSerializer.Deserialize(itemJson, itemKeyType)).IsEqualTo(itemKey);

        var dictType = typeof(Dictionary<,>).MakeGenericType(itemKeyType, typeof(string));
        var dict = Activator.CreateInstance(dictType)!;
        dictType.GetMethod("Add")!.Invoke(dict, [itemKey, "ok"]);
        var dictJson = JsonSerializer.Serialize(dict, dictType);
        await Assert.That(dictJson).IsEqualTo("{\"42\":\"ok\"}");

        var roundTrippedDict = JsonSerializer.Deserialize(dictJson, dictType)!;
        var indexer = dictType.GetProperty("Item")!;
        await Assert.That(indexer.GetValue(roundTrippedDict, [itemKey])).IsEqualTo("ok");

        // Single-part string alternate key serializes as JSON string scalar.
        var skuKey = Activator.CreateInstance(itemBySkuType, "SKU-1")!;
        var skuJson = JsonSerializer.Serialize(skuKey, itemBySkuType);
        await Assert.That(skuJson).IsEqualTo("\"SKU-1\"");
        await Assert.That(JsonSerializer.Deserialize(skuJson, itemBySkuType)).IsEqualTo(skuKey);
    }

    [Test]
    public async Task Generated_json_converter_round_trips_csharp_user_type_key_and_nullable()
    {
        var (assembly, ns) = EmitBillingJsonTypes();
        var customerKeyType = assembly.GetType($"{ns}.CustomerKey", throwOnError: true)!;
        var userIdType = assembly.GetType("Domain.UserId", throwOnError: true)!;

        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var userId = Activator.CreateInstance(userIdType, guid)!;
        var customerKey = Activator.CreateInstance(customerKeyType, userId)!;
        var customerJson = JsonSerializer.Serialize(customerKey, customerKeyType);

        await Assert.That(customerJson).IsEqualTo($"\"{guid:D}\"");

        await Assert
            .That(JsonSerializer.Deserialize(customerJson, customerKeyType))
            .IsEqualTo(customerKey);

        var nullableCustomerKeyType = typeof(Nullable<>).MakeGenericType(customerKeyType);

        await Assert
            .That(JsonSerializer.Serialize((object?)null, nullableCustomerKeyType))
            .IsEqualTo("null");

        await Assert.That(JsonSerializer.Deserialize("null", nullableCustomerKeyType)).IsNull();
    }

    [Test]
    public async Task Generated_json_converter_round_trips_multi_part_key_with_naming_policies()
    {
        var (assembly, ns) = EmitBillingJsonTypes();

        var customerAltType = assembly.GetType(
            $"{ns}.CustomerByTenantIdAndCode",
            throwOnError: true
        )!;

        var tenant = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var altKey = Activator.CreateInstance(customerAltType, tenant, "A1")!;

        var pascalJson = JsonSerializer.Serialize(altKey, customerAltType);
        await Assert.That(pascalJson).IsEqualTo($"{{\"TenantId\":\"{tenant:D}\",\"Code\":\"A1\"}}");

        await Assert
            .That(JsonSerializer.Deserialize(pascalJson, customerAltType))
            .IsEqualTo(altKey);

        var camelJson = JsonSerializer.Serialize(altKey, customerAltType, CamelCaseOptions);
        await Assert.That(camelJson).IsEqualTo($"{{\"tenantId\":\"{tenant:D}\",\"code\":\"A1\"}}");

        await Assert
            .That(JsonSerializer.Deserialize(camelJson, customerAltType, CamelCaseOptions))
            .IsEqualTo(altKey);

        var snakeJson = JsonSerializer.Serialize(altKey, customerAltType, SnakeCaseOptions);
        await Assert.That(snakeJson).IsEqualTo($"{{\"tenant_id\":\"{tenant:D}\",\"code\":\"A1\"}}");

        await Assert
            .That(JsonSerializer.Deserialize(snakeJson, customerAltType, SnakeCaseOptions))
            .IsEqualTo(altKey);

        var withExtra =
            $"{{\"extra\":{{\"nested\":[1,2]}},\"CODE\":\"A1\",\"TENANTID\":\"{tenant:D}\"}}";

        await Assert
            .That(JsonSerializer.Deserialize(withExtra, customerAltType, CaseInsensitiveOptions))
            .IsEqualTo(altKey);
    }

    [Test]
    public async Task Generated_json_converter_rejects_missing_properties_and_malformed_tokens()
    {
        var (assembly, ns) = EmitBillingJsonTypes();
        var itemKeyType = assembly.GetType($"{ns}.ItemKey", throwOnError: true)!;

        var customerAltType = assembly.GetType(
            $"{ns}.CustomerByTenantIdAndCode",
            throwOnError: true
        )!;

        var dictType = typeof(Dictionary<,>).MakeGenericType(itemKeyType, typeof(string));
        var tenant = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        await Assert
            .That(() =>
                JsonSerializer.Deserialize($"{{\"TenantId\":\"{tenant:D}\"}}", customerAltType)
            )
            .Throws<JsonException>();

        await Assert
            .That(() => JsonSerializer.Deserialize("\"not-an-object\"", customerAltType))
            .Throws<JsonException>();

        await Assert
            .That(() => JsonSerializer.Deserialize("\"not-an-int\"", itemKeyType))
            .Throws<JsonException>();

        await Assert
            .That(() =>
                JsonSerializer.Deserialize(
                    "{\"TenantId\":\"bad-guid\",\"Code\":\"A1\"}",
                    customerAltType
                )
            )
            .Throws<JsonException>();

        await Assert
            .That(() => JsonSerializer.Deserialize("{\"not-an-int\":\"v\"}", dictType))
            .Throws<JsonException>();
    }

    [Test]
    public async Task Optional_all_shared_reference_collapsed_to_primary_key_is_null_when_nullable_shared_part_is_null()
    {
        const string schema = """
            module school;

            entity Student {
              id: Uuid @primary;
              tenant_id: Uuid;

              rules {
                unique(tenant_id, id);
              }
            }

            entity Holder {
              id: Int @primary;
              tenant_id: Uuid?;
              student_id: Uuid;
              student: Student? by (tenant_id shared, id shared with student_id);
            }
            """;

        const string probe = """
            using System;
            using Goodb.Abstractions.Querying;
            using Schema.School;

            public sealed class FakeRow(object?[] values) : IFieldReader
            {
                public bool IsNull(int ordinal) => values[ordinal] is null;
                public T GetValue<T>(int ordinal) => (T)values[ordinal]!;
                public T[] GetArray<T>(int ordinal) => throw new NotSupportedException();
                public System.Collections.Generic.Dictionary<TKey, TValue> GetMap<TKey, TValue>(
                    int ordinal
                )
                    where TKey : notnull => throw new NotSupportedException();
                public ICollectionReader GetCollection(int ordinal) =>
                    throw new NotSupportedException();
            }

            public static class MaterializerProbe
            {
                public static (bool IsNullWhenTenantMissing, bool MatchesWhenPresent) Check()
                {
                    var tenant = Guid.Parse("11111111-2222-3333-4444-555555555555");
                    var student = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                    var binding = new HolderBinding();

                    var missing = binding.Materialize(new FakeRow([1, null, student]));
                    var present = binding.Materialize(new FakeRow([2, tenant, student]));

                    return (missing.Student is null, present.Student == new StudentKey(student));
                }
            }
            """;

        var assembly = EmitAndLoad(schema, probe);
        var check = assembly.GetType("MaterializerProbe", throwOnError: true)!.GetMethod("Check")!;

        var result = ((bool IsNullWhenTenantMissing, bool MatchesWhenPresent))
            check.Invoke(null, null)!;

        await Assert.That(result.IsNullWhenTenantMissing).IsTrue();
        await Assert.That(result.MatchesWhenPresent).IsTrue();
    }

    [Test]
    public async Task Unshared_reference_holding_whole_primary_key_in_owner_primary_key_compiles_cleanly()
    {
        const string schema = """
            module school;

            entity Student {
              id: Uuid @primary;
              tenant_id: Uuid;

              rules {
                unique(tenant_id, id);
              }
            }

            entity Badge {
              student: Student by (tenant_id, id);
              seq: Int;

              rules {
                primary(student, seq);
              }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(schema, "");

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task Key_type_name_collisions_report_ORM632_and_preserve_ORM343_for_composite_pk()
    {
        // 1. Entity colliding with single-part <Entity>Key -> ORM632 (and skipped so no CS0101).
        const string singlePkCollision = """
            module app;
            entity Student { id: Int @primary; }
            entity StudentKey { id: Int @primary; }
            """;

        var r1 = Run(singlePkCollision);
        await Assert.That(r1.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM632"]);
        await Assert.That(GeneratedCodeCompilation.Errors(singlePkCollision, "")).IsEmpty();

        // 2. Entity colliding with <Entity>By<Parts> -> ORM632.
        const string alternateEntityCollision = """
            module app;
            entity Room { id: Int @primary; code: String @unique; }
            entity RoomByCode { id: Int @primary; }
            """;

        var r2 = Run(alternateEntityCollision);
        await Assert.That(r2.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM632"]);
        await Assert.That(GeneratedCodeCompilation.Errors(alternateEntityCollision, "")).IsEmpty();

        // 3. Record colliding with <Entity>Key -> ORM632.
        const string recordCollision = """
            module app;
            entity Room { id: Int @primary; }
            record RoomKey { id: Int; }
            """;

        var r3 = Run(recordCollision);
        await Assert.That(r3.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM632"]);
        await Assert.That(GeneratedCodeCompilation.Errors(recordCollision, "")).IsEmpty();

        // 4. Two distinct uniques on the same entity producing the same PascalCase alternate key name -> ORM632.
        const string duplicateAlternateName = """
            module app;
            entity Room {
              id: Int @primary;
              tenant_id: Int;
              code: String;
              tenant_id_and_code: String @unique;

              rules {
                unique(tenant_id, code);
              }
            }
            """;

        var r4 = Run(duplicateAlternateName);
        await Assert.That(r4.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM632"]);
        await Assert.That(GeneratedCodeCompilation.Errors(duplicateAlternateName, "")).IsEmpty();

        // 5. Key member whose PascalCase name equals its enclosing single-part key struct name -> ORM632 (no CS0542).
        const string memberMatchesKeyType = """
            module app;
            entity Foo { foo_key: Int @primary; }
            """;

        var r5 = Run(memberMatchesKeyType);
        await Assert.That(r5.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM632"]);
        await Assert.That(GeneratedCodeCompilation.Errors(memberMatchesKeyType, "")).IsEmpty();

        // 6. Composite-PK <Entity>Key colliding with an entity reports ORM343 and suppresses duplicate struct emission.
        const string compositePkCollision = """
            module app;
            entity Seat { row: Int; col: Int; rules { primary(row, col); } }
            entity SeatKey { id: Int @primary; }
            """;

        var r6 = Run(compositePkCollision);
        await Assert.That(r6.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM343"]);
        await Assert.That(GeneratedCodeCompilation.Errors(compositePkCollision, "")).IsEmpty();

        // 7. Entity or record colliding with {Module}KeyExtensions -> ORM131 (and suppressed so no CS0101).
        const string extensionsEntityCollision = """
            module app;
            entity AppKeyExtensions { id: Int @primary; }
            """;

        var r7 = Run(extensionsEntityCollision);
        await Assert.That(r7.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM131"]);
        await Assert.That(GeneratedCodeCompilation.Errors(extensionsEntityCollision, "")).IsEmpty();

        const string extensionsRecordCollision = """
            module app;
            entity User { id: Int @primary; }
            record AppKeyExtensions { id: Int; }
            """;

        var r8 = Run(extensionsRecordCollision);
        await Assert.That(r8.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM131"]);
        await Assert.That(GeneratedCodeCompilation.Errors(extensionsRecordCollision, "")).IsEmpty();
    }

    [Test]
    public async Task Cross_namespace_map_whole_item_qualifies_reference_key_type_cleanly()
    {
        const string school = """
            module school;

            entity Room {
              id: Int @primary;
              code: String @unique;
            }

            entity Roster {
              id: Int @primary;
              slots: Map<String, Slot>(key: label);
            }

            entity Slot {
              id: Int @primary;
              roster: Roster;
              room: Room by (code);
              backup: Room? by (code);
              label: String;

              rules {
                unique(roster, label);
              }
            }
            """;

        const string reporting = """
            module reporting;

            query slot_at(id: Int, label: String) {
              from r in school.Roster
              where r.id == id
              select {
                slot = r.slots[label]
              }
            }
            """;

        var compilation = Compile(
            [("schema/school/school.goql", school), ("schema/reporting/reporting.goql", reporting)],
            ""
        );

        var errors = compilation
            .GetDiagnostics()
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .ToList();

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task Composite_key_with_converter_named_parts_avoids_nested_converter_collision()
    {
        const string schema = """
            module app;

            entity Weird {
              json_converter: Int;
              key_json_converter: String;

              rules {
                primary(json_converter, key_json_converter);
              }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(schema, "");

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task Generated_json_converters_round_trip_all_key_scalar_codecs()
    {
        const string schema = """
            module codecs;

            entity CharEnt { id: Char @primary; }
            entity ByteEnt { id: Byte @primary; }
            entity ShortEnt { id: Short @primary; }
            entity LongEnt { id: Long @primary; }
            entity FloatEnt { id: Float @primary; }
            entity DoubleEnt { id: Double @primary; }
            entity DecimalEnt { id: Decimal @primary; }
            entity BoolEnt { id: Bool @primary; }
            entity DateEnt { id: Date @primary; }
            entity TimeEnt { id: Time @primary; }
            entity InstantEnt { id: DateTime @primary; }
            entity LocalEnt { id: LocalDateTime @primary; }
            """;

        var assembly = EmitAndLoad(schema, "");

        var sample =
            assembly.GetType("Schema.Codecs.CharEntKey", throwOnError: false)
            ?? assembly.GetType("TypedKeysTest.Schema.Codecs.CharEntKey", throwOnError: true)!;

        var ns = sample.Namespace!;

        (string Name, object Value, string ExpectedJson, string ExpectedKey)[] cases =
        [
            ("CharEntKey", 'Z', "\"Z\"", "Z"),
            ("ByteEntKey", (byte)7, "7", "7"),
            ("ShortEntKey", (short)-12, "-12", "-12"),
            ("LongEntKey", 9_000_000_000L, "9000000000", "9000000000"),
            ("FloatEntKey", 1.5f, "1.5", "1.5"),
            ("DoubleEntKey", 2.25d, "2.25", "2.25"),
            ("DecimalEntKey", 12.34m, "12.34", "12.34"),
            ("BoolEntKey", true, "true", "true"),
            ("DateEntKey", new DateOnly(2026, 12, 29), "\"2026-12-29\"", "2026-12-29"),
            ("TimeEntKey", new TimeOnly(14, 30, 15), "\"14:30:15.0000000\"", "14:30:15.0000000"),
            (
                "InstantEntKey",
                new DateTime(2026, 12, 29, 14, 30, 0, DateTimeKind.Utc),
                "\"2026-12-29T14:30:00Z\"",
                "2026-12-29T14:30:00.0000000Z"
            ),
            (
                "LocalEntKey",
                new DateTime(2026, 12, 29, 14, 30, 0, DateTimeKind.Unspecified),
                "\"2026-12-29T14:30:00\"",
                "2026-12-29T14:30:00.0000000"
            ),
        ];

        foreach (var (name, raw, expectedJson, expectedKey) in cases)
        {
            var keyType = assembly.GetType($"{ns}.{name}", throwOnError: true)!;
            var key = Activator.CreateInstance(keyType, raw)!;

            var json = JsonSerializer.Serialize(key, keyType);
            await Assert.That(json).IsEqualTo(expectedJson);
            await Assert.That(JsonSerializer.Deserialize(json, keyType)).IsEqualTo(key);

            var dictType = typeof(Dictionary<,>).MakeGenericType(keyType, typeof(string));
            var dict = Activator.CreateInstance(dictType)!;
            dictType.GetMethod("Add")!.Invoke(dict, [key, "ok"]);

            var dictJson = JsonSerializer.Serialize(dict, dictType);
            await Assert.That(dictJson).IsEqualTo($"{{\"{expectedKey}\":\"ok\"}}");

            var back = JsonSerializer.Deserialize(dictJson, dictType)!;
            await Assert.That(dictType.GetProperty("Item")!.GetValue(back, [key])).IsEqualTo("ok");
        }
    }

    [Test]
    [Arguments(
        "primary(room, room_id)",
        "SeatKey",
        "room_id",
        """
            module app;
            entity Room { id: Int @primary; }
            entity Seat { room: Room; room_id: Int @column("other"); rules { primary(room, room_id); } }
            """
    )]
    [Arguments(
        "unique(room, room_id)",
        "SeatByRoomAndRoomId",
        "room_id",
        """
            module app;
            entity Room { id: Int @primary; }
            entity Seat { id: Int @primary; room: Room; room_id: Int @column("other"); rules { unique(room, room_id); } }
            """
    )]
    [Arguments(
        "primary(slot, slot_row)",
        "SeatKey",
        "slot_row",
        """
            module app;
            entity Slot { row: Int; col: Int; rules { primary(row, col); } }
            entity Seat { slot: Slot; slot_row: Int @column("other"); rules { primary(slot, slot_row); } }
            """
    )]
    [Arguments(
        "unique(slot, slot_row)",
        "SeatBySlotAndSlotRow",
        "slot_row",
        """
            module app;
            entity Slot { row: Int; col: Int; rules { primary(row, col); } }
            entity Seat { id: Int @primary; slot: Slot; slot_row: Int @column("other"); rules { unique(slot, slot_row); } }
            """
    )]
    [Arguments(
        "primary(room, room_id) with shared tenant",
        "SeatKey",
        "room_id",
        """
            module app;
            entity Room { id: Int @primary; tenant_id: Uuid; rules { unique(tenant_id, id); } }
            entity Seat { tenant_id: Uuid; room: Room by (tenant_id shared, id); room_id: Int @column("other"); rules { primary(room, room_id); } }
            """
    )]
    [Arguments(
        "primary(room, org_id) with shared reference",
        "SeatKey",
        "org_id",
        """
            module app;
            entity Org { id: Int @primary; }
            entity Room { org: Org; code: String; rules { primary(org, code); } }
            entity Seat { org: Org; org_id: Int @column("other"); room: Room by (org shared, code); rules { primary(room, org_id); } }
            """
    )]
    public async Task Duplicate_key_part_names_report_ORM028_at_member_and_omit_key_type(
        string _,
        string omittedKeyType,
        string offendingMember,
        string schema
    )
    {
        var result = Run(schema);

        var orm028 = result.Diagnostics.Where(x => x.Id == "ORM028").ToList();

        await Assert.That(orm028.Count).IsEqualTo(1);

        var span = orm028[0].Location.SourceSpan;
        await Assert.That(schema.Substring(span.Start, span.Length)).IsEqualTo(offendingMember);

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));
        await Assert.That(generated).DoesNotContain($"record struct {omittedKeyType}");
        await Assert.That(GeneratedCodeCompilation.Errors(schema, string.Empty)).IsEmpty();
    }

    [Test]
    public async Task Member_matching_reference_key_part_name_outside_a_key_is_allowed()
    {
        const string schema = """
            module app;

            entity Room { id: Int @primary; }

            entity Seat {
              id: Int @primary;
              room: Room;
              room_id: Int @column("other");
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(GeneratedCodeCompilation.Errors(schema, string.Empty)).IsEmpty();
    }

    [Test]
    public async Task Generated_json_converter_honors_number_handling_for_single_part_integer_keys()
    {
        const string schema = """
            module nums;

            scalar BigId extending Long @csharp("Domain.BigId", converter: "Domain.BigIdConverter");

            entity Ledger { id: Long @primary; }
            entity CustomLedger { id: BigId @primary; }
            """;

        const string domain = """
            using Goodb.Abstractions.Mapping;

            namespace Domain
            {
                public readonly record struct BigId(long Value);

                public sealed class BigIdConverter : IDatabaseConverter<BigId, long>
                {
                    public static long ToDatabase(BigId value) => value.Value;
                    public static BigId FromDatabase(long value) => new(value);
                }
            }
            """;

        var assembly = EmitAndLoad(schema, domain);

        var ledgerKeyType =
            assembly.GetType("Schema.Nums.LedgerKey", throwOnError: false)
            ?? assembly.GetType("TypedKeysTest.Schema.Nums.LedgerKey", throwOnError: true)!;

        var ns = ledgerKeyType.Namespace!;
        var customKeyType = assembly.GetType($"{ns}.CustomLedgerKey", throwOnError: true)!;
        var bigIdType = assembly.GetType("Domain.BigId", throwOnError: true)!;

        // 2^53 + 1: loses precision in JavaScript unless written as a JSON string.
        const long beyondSafeInt = 9_007_199_254_740_993L;
        var ledgerKey = Activator.CreateInstance(ledgerKeyType, beyondSafeInt)!;

        await Assert
            .That(JsonSerializer.Serialize(ledgerKey, ledgerKeyType, WriteAsStringOptions))
            .IsEqualTo("\"9007199254740993\"");

        await Assert
            .That(
                JsonSerializer.Deserialize(
                    "\"9007199254740993\"",
                    ledgerKeyType,
                    JsonSerializerOptions.Web
                )
            )
            .IsEqualTo(ledgerKey);

        await Assert
            .That(() => JsonSerializer.Deserialize("\"9007199254740993\"", ledgerKeyType))
            .Throws<JsonException>();

        var bigId = Activator.CreateInstance(bigIdType, beyondSafeInt)!;
        var customKey = Activator.CreateInstance(customKeyType, bigId)!;

        await Assert
            .That(JsonSerializer.Serialize(customKey, customKeyType, WriteAsStringOptions))
            .IsEqualTo("\"9007199254740993\"");

        await Assert
            .That(
                JsonSerializer.Deserialize(
                    "\"9007199254740993\"",
                    customKeyType,
                    JsonSerializerOptions.Web
                )
            )
            .IsEqualTo(customKey);
    }

    [Test]
    public async Task Generated_json_converter_honors_named_floating_point_literals_for_double_keys()
    {
        const string schema = """
            module nums;

            entity Measurement { id: Double @primary; }
            """;

        var assembly = EmitAndLoad(schema, string.Empty);

        var measurementKeyType =
            assembly.GetType("Schema.Nums.MeasurementKey", throwOnError: false)
            ?? assembly.GetType("TypedKeysTest.Schema.Nums.MeasurementKey", throwOnError: true)!;

        var nanKey = Activator.CreateInstance(measurementKeyType, double.NaN)!;
        var infKey = Activator.CreateInstance(measurementKeyType, double.PositiveInfinity)!;
        var negInfKey = Activator.CreateInstance(measurementKeyType, double.NegativeInfinity)!;

        await Assert
            .That(JsonSerializer.Serialize(nanKey, measurementKeyType, NamedFloatingPointOptions))
            .IsEqualTo("\"NaN\"");

        await Assert
            .That(JsonSerializer.Serialize(infKey, measurementKeyType, NamedFloatingPointOptions))
            .IsEqualTo("\"Infinity\"");

        await Assert
            .That(
                JsonSerializer.Serialize(negInfKey, measurementKeyType, NamedFloatingPointOptions)
            )
            .IsEqualTo("\"-Infinity\"");

        await Assert
            .That(
                JsonSerializer.Deserialize("\"NaN\"", measurementKeyType, NamedFloatingPointOptions)
            )
            .IsEqualTo(nanKey);

        await Assert
            .That(
                JsonSerializer.Deserialize(
                    "\"-Infinity\"",
                    measurementKeyType,
                    NamedFloatingPointOptions
                )
            )
            .IsEqualTo(negInfKey);

        // AllowReadingFromString alone must NOT accept named floating-point literals.
        await Assert
            .That(() =>
                JsonSerializer.Deserialize("\"NaN\"", measurementKeyType, JsonSerializerOptions.Web)
            )
            .Throws<JsonException>();

        // WriteAsString without AllowNamedFloatingPointLiterals refuses non-finite values.
        await Assert
            .That(() => JsonSerializer.Serialize(nanKey, measurementKeyType, WriteAsStringOptions))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task Generated_json_converter_honors_number_handling_for_multi_part_keys()
    {
        const string schema = """
            module nums;

            entity Entry {
              tenant: Long;
              seq: Int;
              amount: Decimal;
              score: Double;

              rules {
                primary(tenant, seq, amount, score);
              }
            }
            """;

        var assembly = EmitAndLoad(schema, string.Empty);

        var entryKeyType =
            assembly.GetType("Schema.Nums.EntryKey", throwOnError: false)
            ?? assembly.GetType("TypedKeysTest.Schema.Nums.EntryKey", throwOnError: true)!;

        const long beyondSafeInt = 9_007_199_254_740_993L;
        var key = Activator.CreateInstance(entryKeyType, beyondSafeInt, 42, 12.5m, 3.25d)!;

        var json = JsonSerializer.Serialize(key, entryKeyType, WebWriteAsStringOptions);

        await Assert
            .That(json)
            .IsEqualTo(
                "{\"tenant\":\"9007199254740993\",\"seq\":\"42\",\"amount\":\"12.5\",\"score\":\"3.25\"}"
            );

        await Assert
            .That(JsonSerializer.Deserialize(json, entryKeyType, JsonSerializerOptions.Web))
            .IsEqualTo(key);

        await Assert
            .That(() => JsonSerializer.Deserialize(json, entryKeyType, CamelCaseOptions))
            .Throws<JsonException>();
    }

    private static (Assembly Assembly, string Namespace) EmitBillingJsonTypes()
    {
        var assembly = EmitAndLoad(BillingJsonSchema, BillingJsonDomain);

        var customerKeyType =
            assembly.GetType("Schema.Billing.CustomerKey", throwOnError: false)
            ?? assembly.GetType("TypedKeysTest.Schema.Billing.CustomerKey", throwOnError: true)!;

        return (assembly, customerKeyType.Namespace!);
    }

    private static GeneratorDriverRunResult Run(string goql) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();

    private static string Source(GeneratorDriverRunResult result, string suffix) =>
        result
            .Results[0]
            .GeneratedSources.Single(x => x.HintName.EndsWith(suffix, StringComparison.Ordinal))
            .SourceText.ToString();

    private static Compilation Compile(string goql, string userCode) =>
        Compile([("schema/app.goql", goql)], userCode);

    private static Compilation Compile(
        IReadOnlyList<(string Path, string Content)> files,
        string userCode
    )
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);

        var compilation = CSharpCompilation.Create(
            "TypedKeysTest",
            [CSharpSyntaxTree.ParseText(userCode, parseOptions)],
            GeneratedCodeCompilation.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var texts = files
            .Select(x => (AdditionalText)new TestAdditionalText(x.Path, x.Content))
            .ToArray();

        CSharpGeneratorDriver
            .Create(
                generators: [new GoodbGenerator().AsSourceGenerator()],
                additionalTexts: texts,
                parseOptions: parseOptions,
                optionsProvider: new TestOptionsProvider([])
            )
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var genDiagnostics);

        if (genDiagnostics.Length > 0)
        {
            throw new InvalidOperationException(
                "Generator diagnostics:\n"
                    + string.Join("\n", genDiagnostics.Select(x => x.ToString()))
            );
        }

        return output;
    }

    private static Assembly EmitAndLoad(string goql, string userCode)
    {
        var compilation = Compile(goql, userCode);

        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);

        if (!emit.Success)
        {
            var messages = string.Join(
                "\n",
                emit.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                    .Select(x => x.ToString())
            );

            throw new InvalidOperationException($"Compilation failed:\n{messages}");
        }

        stream.Position = 0;

        return new AssemblyLoadContext(name: null, isCollectible: true).LoadFromStream(stream);
    }
}
