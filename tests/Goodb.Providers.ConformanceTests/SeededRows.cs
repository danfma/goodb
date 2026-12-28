namespace Goodb.Providers.ConformanceTests;

/// <summary>The migrations that make the schema of <c>schema/seeded.goql</c> and write its rows (031).</summary>
internal static class SeededRows
{
    public const string Schema = """
        module seeded;

        create module seeded;

        create entity Sample {
          id: Int @primary;
          text: String;
          letter: Char;
          tiny: Byte;
          small: Short;
          number: Int;
          big: Long;
          single: Float;
          wide: Double;
          exact: Decimal;
          flag: Bool;
          key: Uuid;
          at: DateTime;
          wall: LocalDateTime;
          day: Date;
          hour: Time;
          document: Json;
          raw: JsonText;
          badge: String @max_length(40);
          missing: String?;
          words: List<String>;
          counts: Set<Int>;
          prices: Bag<Decimal>;
          instants: Set<DateTime>;
          walls: List<LocalDateTime>;
          days: List<Date>;
          hours: List<Time>;
          keys: Set<Uuid>;
          marks: Map<String, DateTime>;
          totals: Map<Int, Decimal>;
        }

        create entity Stamp {
          id: Long @primary @generated;
          sample: Sample;
          state: String @default("new");
          made: DateTime @default(std::now());
          said: DateTime;
          version: Int @concurrency;
          label: String @unique;
        }
        """;

    // The values of 'write_sample' and 'fill_sample_first', as the row 2.
    public const string Rows = """
        module seeded;

        insert Sample s {
          s.id = 2
          s.text = "it's a \\ \"row\" -- $1 ?; @p1
        of two lines"
          s.letter = "'"
          s.tiny = 255
          s.small = -32768
          s.number = -2147483648
          s.big = -9223372036854775808
          s.single = -0.1
          s.wide = 2
          s.exact = -12345.600
          s.flag = true
          s.key = "abcdef01-2345-6789-abcd-ef0123456789"
          s.at = "2024-02-29T23:59:59.999999-03:00"
          s.wall = "2024-02-29T23:59:59.5"
          s.day = "2024-02-29"
          s.hour = "10:00:00.500001"
          s.document = "{\"a\": [1, \"it's\"]}"
          s.raw = "{ \"b\" :  2 }"
          s.badge = "gold"
        }

        update Sample s where s.id == 2 && s.big == -9223372036854775808 && s.exact == -12345.600
            && s.at == "2024-02-29T23:59:59.999999-03:00" && s.key == "ABCDEF01-2345-6789-ABCD-EF0123456789" set {
          s.words += "it's \"one\""
          s.counts += -5
          s.prices += 1.50
          s.instants += "2024-03-01T05:30:00.5+05:30"
          s.walls += "2024-03-01 00:00"
          s.days += "2024-12-31"
          s.hours += "23:59:59.999999"
          s.keys += "FEDCBA98-7654-3210-FEDC-BA9876543210"
          s.marks["it's"] = "2024-03-01T00:00:00Z"
          s.totals[-1] = 0.10
        }

        insert Stamp s { s.sample = 2 s.said = std::now() s.label = "by migration" }

        insert Stamp s { s.sample = 2 s.said = std::now() s.label = "removed" }

        insert Stamp s matched by s.label { s.sample = 2 s.said = std::now() s.label = "by migration" }
          else discard;

        update Stamp s where s.label == "removed" set { s.state = "gone" }

        delete Stamp s where s.state == "gone";
        """;
}
