using System.Collections.Generic;
using System.Linq;
using Goodb.SharedParts;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>A shared member of a reference, as a failure names it.</summary>
/// <param name="Entity">The entity that is written, as <c>module.Entity</c>.</param>
/// <param name="Reference">The reference that is given a key.</param>
/// <param name="Member">The member of the entity that the reference shares.</param>
internal sealed record SharedMemberName(string Entity, string Reference, string Member);

/// <summary>What a key that is assigned to a reference says of a column that the reference shares (040).</summary>
/// <param name="Name">The member.</param>
/// <param name="Column">The column of the row that holds it.</param>
/// <param name="Stored">What the column is kept as.</param>
/// <param name="Carrier">A column of the reference itself that the same assignment writes.</param>
internal sealed record SharedPartClaim(
    SharedMemberName Name,
    string Column,
    StoredType Stored,
    string Carrier
)
{
    public GoodbType Type => Stored.Value;

    /// <summary>The part of a key that a parameter or a binding holds; null for a copied one.</summary>
    public SqlInput? Input { get; init; }

    /// <summary>
    /// The part of a key that is read as an expression, of the row or of a record of the caller (055); null for one that
    /// a parameter or a binding holds.
    /// </summary>
    public SqlExpr? Copied { get; init; }

    /// <summary>Whether there may be no key, whose part is then not compared.</summary>
    public bool MayBeMissing { get; init; }
}

/// <summary>A shared part that the caller gives both values of, which C# compares.</summary>
/// <param name="Name">The member.</param>
/// <param name="Claimed">The part of the key.</param>
/// <param name="Held">The value that the member is assigned.</param>
internal sealed record SharedPartCheck(SharedMemberName Name, SqlBind Claimed, SqlBind Held)
{
    /// <summary>Whether a value is the result of an earlier statement, which has to run first.</summary>
    public bool WaitsForABinding => Claimed.Input is BindingInput || Held.Input is BindingInput;

    /// <summary>Whether a value is of an item of the list that the insert writes, each of which is compared (055).</summary>
    public bool IsOfItems => Claimed.Input is RowColumnInput || Held.Input is RowColumnInput;

    /// <summary>Whether there may be no key, whose part is then not compared.</summary>
    public bool ClaimMayBeMissing { get; init; }
}

/// <summary>The row that exists when a statement changes it.</summary>
/// <param name="Alias">What names its columns; null where they are written bare.</param>
/// <param name="Fixed">The columns that the statement holds to a value it binds.</param>
internal sealed record StoredRow(string? Alias, FixedColumns Fixed);

/// <summary>
/// Decides where each shared part of a key is compared with the member of the row (040): in C# when the caller gives
/// both, as an assignment or as what a <c>where</c> or a conflict key fixes, and otherwise in the statement itself,
/// which then fails before it writes a row.
/// </summary>
internal sealed class SharedPartComparisons(UnitScope scope)
{
    private readonly List<SharedPartCheck> _checks = [];

    /// <summary>The comparisons that are left to C#, of every list of assignments given to <see cref="Apply"/>.</summary>
    public IReadOnlyList<SharedPartCheck> Checks => _checks;

    /// <summary>Returns the assignments, those that carry a comparison with it.</summary>
    /// <param name="assigned">What the command assigns.</param>
    /// <param name="filled">What the schema adds to them.</param>
    /// <param name="claims">What the assigned keys say of shared members.</param>
    /// <param name="stored">The row that is changed; null for an insert.</param>
    public IReadOnlyList<SqlAssignment> Apply(
        IReadOnlyList<SqlAssignment> assigned,
        IEnumerable<SqlAssignment> filled,
        IReadOnlyList<SharedPartClaim> claims,
        StoredRow? stored
    )
    {
        if (claims.Count == 0)
        {
            return assigned;
        }

        var written = assigned.Concat(filled).ToList();

        var tests = claims
            .Select(x => (x.Carrier, Test: TestOf(x, written, stored)))
            .Where(x => x.Test is not null)
            .ToLookup(x => x.Carrier, x => x.Test!);

        return
        [
            .. assigned.Select(x =>
                tests.Contains(x.Column)
                    ? x with
                    {
                        Value = new SharedPartValue(x.Value, [.. tests[x.Column]]),
                    }
                    : x
            ),
        ];
    }

    // The comparison the statement makes, or null where it makes none.
    private SharedPartTest? TestOf(
        SharedPartClaim claim,
        IReadOnlyList<SqlAssignment> written,
        StoredRow? stored
    )
    {
        var given = written.FirstOrDefault(x => x.Column == claim.Column)?.Value;

        if (InputOf(claim) is { } input && KnownValue(claim, given, stored) is { } held)
        {
            LeaveToCSharp(claim, input, held);

            return null;
        }

        // A key copied from the very column it has to agree with cannot differ from it.
        if (given is null && claim.Copied is { } copied && Reads(copied, claim.Column))
        {
            return null;
        }

        // Only an entity that the schema refuses leaves an insert without it, as with a default of another type: there is
        // nothing to compare with, and the diagnostic of the schema stops the build.
        return given is null && stored is null ? null : InStatement(claim, given, stored);
    }

    // The part of the key as the caller gives it, or null where only the database knows it.
    private SqlInput? InputOf(SharedPartClaim claim) =>
        claim.Input
        ?? (
            claim.Copied is { } copied && scope.ParameterOf(copied) is { } index
                ? scope.Binds[index - 1].Input
                : null
        );

    // What C# has for the column as the row holds it once written, or null where only the database knows. Every
    // parameter of a command comes from the caller: itself, a binding, a literal or a value of the session (041), which
    // is how a key of another tenant is refused. A member of a record (055) is written as an expression.
    private SqlBind? KnownValue(SharedPartClaim claim, SqlValue? given, StoredRow? stored) =>
        given is not null
            ? scope.ParameterOf(given) is { } index && !MayBeMissing(scope.Binds[index - 1])
                ? scope.Binds[index - 1]
                : null
            : stored
                ?.Fixed.ParametersOf(claim.Column)
                .Select(x => scope.Binds[x - 1])
                .FirstOrDefault(x => ComparesAsInCSharp(claim, x));

    // Whether a row that the database finds equal to the value holds what C# finds equal to it.
    // The conflict key gives its columns without comparing them, so the type of the column is asked here too.
    private bool ComparesAsInCSharp(SharedPartClaim claim, SqlBind value) =>
        value.Type == claim.Type && !claim.Stored.MayEqualAnotherText && !MayBeMissing(value);

    // A NULL finds no row, and when the 'where' shows a parameter a missing one writes no row either (#472).
    private bool MayBeMissing(SqlBind value) =>
        value.Input is ParameterInput { MayBeMissing: true } or BindingInput { MayBeMissing: true }
        || value.Input is BindingInput { Part: null } binding
            && scope.Unit.Bindings[binding.Name] is { IsNullable: true };

    private void LeaveToCSharp(SharedPartClaim claim, SqlInput input, SqlBind held) =>
        _checks.Add(
            new SharedPartCheck(claim.Name, new SqlBind(input, claim.Type, []), held)
            {
                ClaimMayBeMissing = claim.MayBeMissing,
            }
        );

    private SharedPartTest InStatement(SharedPartClaim claim, SqlValue? given, StoredRow? stored)
    {
        var claimed =
            claim.Copied ?? new ParamExpr(scope.Add(claim.Input!, claim.Type), claim.Type);

        var name = claim.Name;

        return new SharedPartTest(
            claimed,
            HeldBy(claim, given, stored),
            claim.Type,
            SharedPartMarker.Write(name.Entity, name.Reference, name.Member)
        );
    }

    private static SqlExpr HeldBy(SharedPartClaim claim, SqlValue? given, StoredRow? stored) =>
        given is not null
            ? SchemaFill.Expression(given, claim.Type)
            : new ColumnExpr(stored!.Alias, claim.Column, claim.Stored);

    private static bool Reads(SqlExpr expression, string column) =>
        expression switch
        {
            GuardedExpr x => Reads(x.Value, column),
            ColumnExpr x => x.Column == column,
            _ => false,
        };
}
