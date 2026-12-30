using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Emits a reflection-free, NativeAOT-clean <c>System.Text.Json.Serialization.JsonConverter&lt;T&gt;</c> nested
/// inside a generated key <c>readonly record struct</c> (086): single-part keys serialize as their scalar JSON value
/// (and support dictionary property names); multi-part keys serialize as JSON objects respecting
/// <c>PropertyNamingPolicy</c> and <c>PropertyNameCaseInsensitive</c>.
/// </summary>
internal static class KeyJsonConverterEmitter
{
    private const string JsonNs = "global::System.Text.Json";
    private const string JsonSer = "global::System.Text.Json.Serialization";
    private const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";
    private const string NumberStyles = "global::System.Globalization.NumberStyles";

    private const string FloatingStringStyle =
        $"{NumberStyles}.AllowLeadingSign | {NumberStyles}.AllowDecimalPoint | {NumberStyles}.AllowExponent";

    private static readonly Dictionary<string, NumericCodecSpec> NumericSpecs = new(
        StringComparer.Ordinal
    )
    {
        ["Byte"] = new(
            "Byte",
            "TryGetByte",
            "byte",
            "byte",
            $"{NumberStyles}.None",
            $"{NumberStyles}.Integer",
            IsFloatingPoint: false
        ),
        ["Short"] = new(
            "Int16",
            "TryGetInt16",
            "short",
            "16-bit integer",
            $"{NumberStyles}.AllowLeadingSign",
            $"{NumberStyles}.Integer",
            IsFloatingPoint: false
        ),
        ["Int"] = new(
            "Int32",
            "TryGetInt32",
            "int",
            "32-bit integer",
            $"{NumberStyles}.AllowLeadingSign",
            $"{NumberStyles}.Integer",
            IsFloatingPoint: false
        ),
        ["Long"] = new(
            "Int64",
            "TryGetInt64",
            "long",
            "64-bit integer",
            $"{NumberStyles}.AllowLeadingSign",
            $"{NumberStyles}.Integer",
            IsFloatingPoint: false
        ),
        ["Float"] = new(
            "Single",
            "TryGetSingle",
            "float",
            "number",
            FloatingStringStyle,
            $"{NumberStyles}.Float",
            IsFloatingPoint: true
        ),
        ["Double"] = new(
            "Double",
            "TryGetDouble",
            "double",
            "number",
            FloatingStringStyle,
            $"{NumberStyles}.Float",
            IsFloatingPoint: true
        ),
        ["Decimal"] = new(
            "Decimal",
            "TryGetDecimal",
            "decimal",
            "decimal number",
            FloatingStringStyle,
            $"{NumberStyles}.Float",
            IsFloatingPoint: false
        ),
    };

    private static readonly Dictionary<string, ScalarJsonCodec> Codecs = BuildCodecs();

    /// <summary>Returns a nested converter class name that does not collide with any key part name.</summary>
    public static string ConverterName(EntityKeyType keyType)
    {
        var taken = new HashSet<string>(keyType.Parts.Select(x => x.Name), StringComparer.Ordinal);

        if (!taken.Contains("JsonConverter"))
        {
            return "JsonConverter";
        }

        if (!taken.Contains("KeyJsonConverter"))
        {
            return "KeyJsonConverter";
        }

        var suffix = 2;

        while (taken.Contains($"KeyJsonConverter{suffix}"))
        {
            suffix++;
        }

        return $"KeyJsonConverter{suffix}";
    }

    /// <summary>Returns the <c>[JsonConverter(typeof(...))]</c> attribute line for <paramref name="keyType"/>.</summary>
    public static string AttributeLine(EntityKeyType keyType) =>
        $"[{JsonSer}.JsonConverter(typeof({keyType.Name}.{ConverterName(keyType)}))]";

    /// <summary>Emits the nested <c>JsonConverter&lt;T&gt;</c> class inside the open key struct.</summary>
    public static void EmitConverterClass(
        SourceWriter writer,
        EntityKeyType keyType,
        TypeAccessibility accessibility
    )
    {
        var converterName = ConverterName(keyType);

        writer.Open(
            $"{accessibility.Keyword()} sealed class {converterName} : {JsonSer}.JsonConverter<{keyType.Name}>"
        );

        if (keyType.Parts.Count == 1)
        {
            EmitSinglePartMethods(writer, keyType.Name, keyType.Parts[0]);
        }
        else
        {
            EmitMultiPartRead(writer, keyType.Name, keyType.Parts);
            writer.Line();
            EmitMultiPartWrite(writer, keyType.Name, keyType.Parts);
        }

        EmitHelpers(writer, keyType.Parts, isSinglePart: keyType.Parts.Count == 1);

        writer.Close();
    }

    private static void EmitSinglePartMethods(
        SourceWriter writer,
        string typeName,
        KeyProperty part
    )
    {
        writer
            .Open(
                $"public override {typeName} Read(ref {JsonNs}.Utf8JsonReader reader, global::System.Type typeToConvert, {JsonNs}.JsonSerializerOptions options)"
            )
            .Line($"return new {typeName}({ReadPartExpression(part)});")
            .Close()
            .Line()
            .Open(
                $"public override void Write({JsonNs}.Utf8JsonWriter writer, {typeName} value, {JsonNs}.JsonSerializerOptions options)"
            )
            .Line(WritePartLine(part, $"value.{part.Name}"))
            .Close()
            .Line()
            .Open(
                $"public override {typeName} ReadAsPropertyName(ref {JsonNs}.Utf8JsonReader reader, global::System.Type typeToConvert, {JsonNs}.JsonSerializerOptions options)"
            )
            .Line(
                $"var __text = reader.GetString() ?? throw new {JsonNs}.JsonException(\"Expected property name.\");"
            )
            .Line($"return new {typeName}({ParsePropertyNameExpression(part, "__text")});")
            .Close()
            .Line()
            .Open(
                $"public override void WriteAsPropertyName({JsonNs}.Utf8JsonWriter writer, {typeName} value, {JsonNs}.JsonSerializerOptions options)"
            )
            .Line(
                $"writer.WritePropertyName({FormatPropertyNameExpression(part, $"value.{part.Name}")});"
            )
            .Close();
    }

    private static void EmitHelpers(
        SourceWriter writer,
        IReadOnlyList<KeyProperty> parts,
        bool isSinglePart
    )
    {
        var emittedNumeric = new HashSet<string>(StringComparer.Ordinal);

        foreach (var part in parts)
        {
            var baseType = BaseDslType(part);

            if (NumericSpecs.TryGetValue(baseType, out var spec) && emittedNumeric.Add(baseType))
            {
                EmitNumericReadHelper(writer, spec);
                EmitNumericWriteHelper(writer, spec);
            }
        }

        if (isSinglePart && BaseDslType(parts[0]) == "Bytes")
        {
            EmitParseBase64(writer);
        }
    }

    private static void EmitNumericReadHelper(SourceWriter writer, NumericCodecSpec spec)
    {
        writer
            .Line()
            .Open(
                $"private static {spec.ClrType} Read{spec.HelperSuffix}(ref {JsonNs}.Utf8JsonReader reader, {JsonNs}.JsonSerializerOptions options)"
            )
            .Open(
                $"if (reader.TokenType == {JsonNs}.JsonTokenType.Number && reader.{spec.TryGet}(out var __number))"
            )
            .Line("return __number;")
            .Close()
            .Line()
            .Open($"if (reader.TokenType == {JsonNs}.JsonTokenType.String)");

        if (spec.IsFloatingPoint)
        {
            writer
                .Line("var __text = reader.GetString();")
                .Line()
                .Open(
                    $"if ((options.NumberHandling & {JsonSer}.JsonNumberHandling.AllowNamedFloatingPointLiterals) != 0)"
                )
                .Line($"if (__text == \"NaN\") {{ return {spec.ClrType}.NaN; }}")
                .Line($"if (__text == \"Infinity\") {{ return {spec.ClrType}.PositiveInfinity; }}")
                .Line($"if (__text == \"-Infinity\") {{ return {spec.ClrType}.NegativeInfinity; }}")
                .Close()
                .Line()
                .Open(
                    $"if ((options.NumberHandling & {JsonSer}.JsonNumberHandling.AllowReadingFromString) != 0"
                        + " && __text is { Length: > 0 } && __text[0] != '+'"
                        + $" && {spec.ClrType}.TryParse(__text, {spec.StringStyle}, {Invariant}, out var __parsed)"
                        + $" && {spec.ClrType}.IsFinite(__parsed))"
                )
                .Line("return __parsed;")
                .Close();
        }
        else
        {
            writer
                .Open(
                    $"if ((options.NumberHandling & {JsonSer}.JsonNumberHandling.AllowReadingFromString) != 0"
                        + " && reader.GetString() is { Length: > 0 } __text && __text[0] != '+'"
                        + $" && {spec.ClrType}.TryParse(__text, {spec.StringStyle}, {Invariant}, out var __parsed))"
                )
                .Line("return __parsed;")
                .Close();
        }

        writer
            .Close()
            .Line()
            .Line($"throw new {JsonNs}.JsonException(\"Expected {spec.Label}.\");")
            .Close();
    }

    private static void EmitNumericWriteHelper(SourceWriter writer, NumericCodecSpec spec)
    {
        writer
            .Line()
            .Open(
                $"private static void Write{spec.HelperSuffix}({JsonNs}.Utf8JsonWriter writer, {spec.ClrType} value, {JsonNs}.JsonSerializerOptions options)"
            );

        if (spec.IsFloatingPoint)
        {
            writer
                .Open($"if (!{spec.ClrType}.IsFinite(value))")
                .Open(
                    $"if ((options.NumberHandling & {JsonSer}.JsonNumberHandling.AllowNamedFloatingPointLiterals) != 0)"
                )
                .Line($"writer.WriteStringValue(value.ToString({Invariant}));")
                .Line("return;")
                .Close()
                .Line()
                .Line("writer.WriteNumberValue(value);")
                .Line("return;")
                .Close()
                .Line();
        }

        writer
            .Open(
                $"if ((options.NumberHandling & {JsonSer}.JsonNumberHandling.WriteAsString) != 0)"
            )
            .Line($"writer.WriteStringValue(value.ToString({Invariant}));")
            .Close()
            .Open("else")
            .Line("writer.WriteNumberValue(value);")
            .Close()
            .Close();
    }

    private static void EmitParseBase64(SourceWriter writer) =>
        writer
            .Line()
            .Open("private static byte[] ParseBase64(string text)")
            .Line("var buffer = new byte[(text.Length * 3 + 3) / 4];")
            .Open("if (!global::System.Convert.TryFromBase64String(text, buffer, out var written))")
            .Line($"throw new {JsonNs}.JsonException(\"Expected base64 property name.\");")
            .Close()
            .Line()
            .Line(
                "return written == buffer.Length ? buffer : global::System.MemoryExtensions.AsSpan(buffer, 0, written).ToArray();"
            )
            .Close();

    private static void EmitMultiPartRead(
        SourceWriter writer,
        string typeName,
        IReadOnlyList<KeyProperty> parts
    )
    {
        writer
            .Open(
                $"public override {typeName} Read(ref {JsonNs}.Utf8JsonReader reader, global::System.Type typeToConvert, {JsonNs}.JsonSerializerOptions options)"
            )
            .Open($"if (reader.TokenType != {JsonNs}.JsonTokenType.StartObject)")
            .Line(
                $"throw new {JsonNs}.JsonException(\"Expected start of object for '{typeName}'.\");"
            )
            .Close()
            .Line();

        EmitMultiPartLocals(writer, parts);
        writer.Line().Open("while (reader.Read())");
        EmitMultiPartEndObject(writer, typeName, parts);
        EmitMultiPartPropertyDispatch(writer, parts);

        writer
            .Close()
            .Line()
            .Line($"throw new {JsonNs}.JsonException(\"Unexpected end of JSON.\");")
            .Close();
    }

    private static void EmitMultiPartLocals(SourceWriter writer, IReadOnlyList<KeyProperty> parts)
    {
        for (var i = 0; i < parts.Count; i++)
        {
            writer.Line($"{parts[i].ClrType} __p{i} = default!;").Line($"bool __has{i} = false;");
        }

        writer.Line(
            "var __cmp = options.PropertyNameCaseInsensitive ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;"
        );

        for (var i = 0; i < parts.Count; i++)
        {
            var literal = Quote(parts[i].Name);

            writer.Line(
                $"var __n{i} = options.PropertyNamingPolicy?.ConvertName({literal}) ?? {literal};"
            );
        }
    }

    private static void EmitMultiPartEndObject(
        SourceWriter writer,
        string typeName,
        IReadOnlyList<KeyProperty> parts
    )
    {
        writer.Open($"if (reader.TokenType == {JsonNs}.JsonTokenType.EndObject)");

        for (var i = 0; i < parts.Count; i++)
        {
            writer.Line(
                $"if (!__has{i}) {{ throw new {JsonNs}.JsonException(\"Missing key property '{parts[i].Name}'.\"); }}"
            );
        }

        var args = string.Join(", ", Enumerable.Range(0, parts.Count).Select(i => $"__p{i}"));

        writer.Line($"return new {typeName}({args});").Close().Line();
    }

    private static void EmitMultiPartPropertyDispatch(
        SourceWriter writer,
        IReadOnlyList<KeyProperty> parts
    )
    {
        writer
            .Open($"if (reader.TokenType != {JsonNs}.JsonTokenType.PropertyName)")
            .Line($"throw new {JsonNs}.JsonException(\"Expected property name.\");")
            .Close()
            .Line()
            .Line("var __name = reader.GetString();")
            .Line(
                $"if (!reader.Read()) {{ throw new {JsonNs}.JsonException(\"Unexpected end of JSON.\"); }}"
            )
            .Line();

        for (var i = 0; i < parts.Count; i++)
        {
            var keyword = i == 0 ? "if" : "else if";

            writer
                .Open($"{keyword} (string.Equals(__name, __n{i}, __cmp))")
                .Line($"__p{i} = {ReadPartExpression(parts[i])};")
                .Line($"__has{i} = true;")
                .Close();
        }

        writer.Open("else").Line("reader.Skip();").Close();
    }

    private static void EmitMultiPartWrite(
        SourceWriter writer,
        string typeName,
        IReadOnlyList<KeyProperty> parts
    )
    {
        writer
            .Open(
                $"public override void Write({JsonNs}.Utf8JsonWriter writer, {typeName} value, {JsonNs}.JsonSerializerOptions options)"
            )
            .Line("writer.WriteStartObject();");

        foreach (var part in parts)
        {
            var literal = Quote(part.Name);

            writer.Line(
                $"writer.WritePropertyName(options.PropertyNamingPolicy?.ConvertName({literal}) ?? {literal});"
            );

            writer.Line(WritePartLine(part, $"value.{part.Name}"));
        }

        writer.Line("writer.WriteEndObject();").Close();
    }

    private static string BaseDslType(KeyProperty part) => part.CSharp?.Base ?? part.DslType;

    private static ScalarJsonCodec CodecFor(KeyProperty part)
    {
        var dslType = BaseDslType(part);

        if (!Codecs.TryGetValue(dslType, out var codec))
        {
            throw new NotSupportedException($"Unsupported key scalar type '{dslType}'.");
        }

        return codec;
    }

    private static string ReadPartExpression(KeyProperty part)
    {
        var baseRead = CodecFor(part).ReadToken();

        return part.CSharp is { } cs ? $"{cs.ConverterName}.FromDatabase({baseRead})" : baseRead;
    }

    private static string WritePartLine(KeyProperty part, string access)
    {
        var value = part.CSharp is { } cs ? $"{cs.ConverterName}.ToDatabase({access})" : access;

        return CodecFor(part).WriteValue(value);
    }

    private static string ParsePropertyNameExpression(KeyProperty part, string text)
    {
        var baseParse = CodecFor(part).ParseKey(text);

        return part.CSharp is { } cs ? $"{cs.ConverterName}.FromDatabase({baseParse})" : baseParse;
    }

    private static string FormatPropertyNameExpression(KeyProperty part, string access)
    {
        var value = part.CSharp is { } cs ? $"{cs.ConverterName}.ToDatabase({access})" : access;

        return CodecFor(part).FormatKey(value);
    }

    private static Dictionary<string, ScalarJsonCodec> BuildCodecs()
    {
        var codecs = new Dictionary<string, ScalarJsonCodec>(StringComparer.Ordinal)
        {
            ["String"] = StringCodec(),
            ["Json"] = StringCodec(),
            ["JsonText"] = StringCodec(),
            ["Char"] = new(
                ReadToken: () =>
                    $"(reader.TokenType == {JsonNs}.JsonTokenType.String && reader.GetString() is {{ Length: 1 }} __ch ? __ch[0] : throw new {JsonNs}.JsonException(\"Expected a single-character string.\"))",
                WriteValue: v =>
                    $"{{ var __ch = {v}; writer.WriteStringValue(global::System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref __ch, 1)); }}",
                ParseKey: t =>
                    $"({t}.Length == 1 ? {t}[0] : throw new {JsonNs}.JsonException(\"Expected a single-character property name.\"))",
                FormatKey: v => $"{v}.ToString()"
            ),
            ["Bool"] = new(
                ReadToken: () =>
                    $"(reader.TokenType == {JsonNs}.JsonTokenType.True ? true : reader.TokenType == {JsonNs}.JsonTokenType.False ? false : throw new {JsonNs}.JsonException(\"Expected boolean value.\"))",
                WriteValue: v => $"writer.WriteBooleanValue({v});",
                ParseKey: t =>
                    $"(bool.TryParse({t}, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected boolean property name.\"))",
                FormatKey: v => $"({v} ? \"true\" : \"false\")"
            ),
            ["Uuid"] = new(
                ReadToken: () =>
                    $"(reader.TokenType == {JsonNs}.JsonTokenType.String && reader.TryGetGuid(out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected GUID string.\"))",
                WriteValue: v => $"writer.WriteStringValue({v});",
                ParseKey: t =>
                    $"(global::System.Guid.TryParse({t}, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected GUID property name.\"))",
                FormatKey: v => $"{v}.ToString(\"D\")"
            ),
            ["DateTime"] = DateTimeCodec(),
            ["LocalDateTime"] = DateTimeCodec(),
            ["Date"] = new(
                ReadToken: () =>
                    $"(reader.TokenType == {JsonNs}.JsonTokenType.String && global::System.DateOnly.TryParseExact(reader.GetString(), \"O\", {Invariant}, global::System.Globalization.DateTimeStyles.None, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected ISO-8601 date string.\"))",
                WriteValue: v => $"writer.WriteStringValue({v}.ToString(\"O\", {Invariant}));",
                ParseKey: t =>
                    $"(global::System.DateOnly.TryParseExact({t}, \"O\", {Invariant}, global::System.Globalization.DateTimeStyles.None, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected ISO-8601 date property name.\"))",
                FormatKey: v => $"{v}.ToString(\"O\", {Invariant})"
            ),
            ["Time"] = new(
                ReadToken: () =>
                    $"(reader.TokenType == {JsonNs}.JsonTokenType.String && global::System.TimeOnly.TryParse(reader.GetString(), {Invariant}, global::System.Globalization.DateTimeStyles.None, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected time string.\"))",
                WriteValue: v => $"writer.WriteStringValue({v}.ToString(\"O\", {Invariant}));",
                ParseKey: t =>
                    $"(global::System.TimeOnly.TryParse({t}, {Invariant}, global::System.Globalization.DateTimeStyles.None, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected time property name.\"))",
                FormatKey: v => $"{v}.ToString(\"O\", {Invariant})"
            ),
            ["Bytes"] = new(
                ReadToken: () =>
                    $"(reader.TokenType == {JsonNs}.JsonTokenType.String && reader.TryGetBytesFromBase64(out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected base64 string.\"))",
                WriteValue: v => $"writer.WriteBase64StringValue({v});",
                ParseKey: t => $"ParseBase64({t})",
                FormatKey: v => $"global::System.Convert.ToBase64String({v})"
            ),
        };

        foreach (var pair in NumericSpecs)
        {
            codecs[pair.Key] = NumberCodec(pair.Value);
        }

        return codecs;
    }

    private static ScalarJsonCodec StringCodec() =>
        new(
            ReadToken: () =>
                $"(reader.TokenType == {JsonNs}.JsonTokenType.String ? reader.GetString()! : throw new {JsonNs}.JsonException(\"Expected string value.\"))",
            WriteValue: v => $"writer.WriteStringValue({v});",
            ParseKey: t => t,
            FormatKey: v => v
        );

    private static ScalarJsonCodec NumberCodec(NumericCodecSpec spec) =>
        new(
            ReadToken: () => $"Read{spec.HelperSuffix}(ref reader, options)",
            WriteValue: v => $"Write{spec.HelperSuffix}(writer, {v}, options);",
            ParseKey: t =>
                $"({spec.ClrType}.TryParse({t}, {spec.KeyStyle}, {Invariant}, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected {spec.Label} property name.\"))",
            FormatKey: v => $"{v}.ToString({Invariant})"
        );

    private static ScalarJsonCodec DateTimeCodec() =>
        new(
            ReadToken: () =>
                $"(reader.TokenType == {JsonNs}.JsonTokenType.String && reader.TryGetDateTime(out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected ISO-8601 date-time string.\"))",
            WriteValue: v => $"writer.WriteStringValue({v});",
            ParseKey: t =>
                $"(global::System.DateTime.TryParse({t}, {Invariant}, global::System.Globalization.DateTimeStyles.RoundtripKind, out var __v) ? __v : throw new {JsonNs}.JsonException(\"Expected ISO-8601 date-time property name.\"))",
            FormatKey: v => $"{v}.ToString(\"O\", {Invariant})"
        );

    private static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private sealed record NumericCodecSpec(
        string HelperSuffix,
        string TryGet,
        string ClrType,
        string Label,
        string StringStyle,
        string KeyStyle,
        bool IsFloatingPoint
    );

    private sealed record ScalarJsonCodec(
        Func<string> ReadToken,
        Func<string, string> WriteValue,
        Func<string, string> ParseKey,
        Func<string, string> FormatKey
    );
}
