namespace Goodb.Migrations.Recording;

/// <summary>Statements that stand at one place in two texts of SQL, and are not the same there.</summary>
/// <param name="Applied">Those of the text that was applied.</param>
/// <param name="OfFile">Those that the file gives now.</param>
internal sealed record StatementDifference(
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> OfFile
);

/// <summary>Where the statements of two texts of SQL differ, so that a person reads all that changed and no more.</summary>
internal static class StatementDifferences
{
    // Beyond it, what stands between the first and the last difference is given whole.
    private const long LargestComparison = 4_000_000;

    public static IReadOnlyList<StatementDifference> Between(string applied, string ofFile)
    {
        var before = StatementsOf(applied);
        var after = StatementsOf(ofFile);
        var shorter = Math.Min(before.Length, after.Length);
        var start = 0;

        while (start < shorter && before[start] == after[start])
        {
            start++;
        }

        var end = 0;

        while (end < shorter - start && before[^(end + 1)] == after[^(end + 1)])
        {
            end++;
        }

        var left = before[start..^end];
        var right = after[start..^end];

        if (left.Length == 0 && right.Length == 0)
        {
            return [];
        }

        return (long)left.Length * right.Length > LargestComparison
            ? [new StatementDifference(left, right)]
            : Aligned(left, right);
    }

    // By the longest list of statements that both have in the same order.
    private static List<StatementDifference> Aligned(string[] left, string[] right)
    {
        var common = CommonFrom(left, right);
        var differences = new List<StatementDifference>();
        var (i, j) = (0, 0);

        while (i < left.Length || j < right.Length)
        {
            var (leftStart, rightStart) = (i, j);

            while (!IsShared(i, j) && (i < left.Length || j < right.Length))
            {
                if (j == right.Length || (i < left.Length && common[i + 1, j] >= common[i, j + 1]))
                {
                    i++;
                }
                else
                {
                    j++;
                }
            }

            if (i > leftStart || j > rightStart)
            {
                differences.Add(new StatementDifference(left[leftStart..i], right[rightStart..j]));
            }

            while (IsShared(i, j))
            {
                i++;
                j++;
            }
        }

        return differences;

        bool IsShared(int x, int y) => x < left.Length && y < right.Length && left[x] == right[y];
    }

    // How many statements the rests of both, from each place on, have in common.
    private static int[,] CommonFrom(string[] left, string[] right)
    {
        var common = new int[left.Length + 1, right.Length + 1];

        for (var i = left.Length - 1; i >= 0; i--)
        {
            for (var j = right.Length - 1; j >= 0; j--)
            {
                common[i, j] =
                    left[i] == right[j]
                        ? common[i + 1, j + 1] + 1
                        : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        return common;
    }

    // The ';' of the last one is not a difference from the same statement with another one after it.
    private static string[] StatementsOf(string sql)
    {
        var whole = sql.EndsWith(';') ? sql[..^1] : sql;

        return whole.Length == 0 ? [] : whole.Split(";\n");
    }
}
