using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Where a call is written: the unit, its module and the functions of the project.</summary>
internal sealed record CallSite(
    string Unit,
    string Module,
    ProjectFunctions Functions,
    CalledFunctions Called,
    System.Func<FunctionInModule, FunctionJudgement>? JudgedSoFar = null
)
{
    /// <summary>What a function that is written in GoodbQL is found to be.</summary>
    public FunctionJudgement Judged(FunctionInModule function) =>
        JudgedSoFar is null ? Functions.Written.Judged(function) : JudgedSoFar(function);

    /// <summary>The type of what a call gives here, or null where it means no function that has one.</summary>
    public GoodbType? ResultTypeOf(FunctionExpression call) =>
        Functions.ResultTypeOf(call, Module, JudgedSoFar);
}

/// <summary>
/// Holds a call of a function to its declaration, and turns it into SQL: the call of one of the database (042), or the
/// body of one that is written in GoodbQL (103).
/// </summary>
internal sealed class FunctionCallTranslator(
    PredicateScope scope,
    PredicateTranslator translator,
    CallSite site
)
{
    private static readonly IReadOnlyDictionary<string, Operand> NoArguments =
        new Dictionary<string, Operand>();

    /// <summary>What <c>ORM703</c> says of an argument that a body reads more than once (103).</summary>
    public static string NotHeld(string function, string parameter, string reason) =>
        $"'{function}' reads '{parameter}' more than once, and this value may be another one each time it is computed; it cannot be computed once {reason}";

    public Operand? Translate(FunctionExpression call) =>
        site.Functions.Written.Find(call.Library ?? site.Module, call.Name) is { } written
            ? Written(call, written)
            : OfTheDatabase(call);

    private Operand? OfTheDatabase(FunctionExpression call)
    {
        if (Resolve(call) is not { } function)
        {
            return null;
        }

        if (function.GivesNothing)
        {
            scope.Report(
                DiagnosticDescriptors.FunctionNotCalledHere,
                call.Location,
                call.Written,
                "an expression",
                ReasonsOfNoCall.GivesNoValue
            );

            return null;
        }

        if (TranslateCall(call, function) is not var (sql, arguments))
        {
            return null;
        }

        return new Operand(sql, GoodbType.From(function.ResultType))
        {
            Absence = function.ResultCanBeNull
                ? arguments.Aggregate(Absence.Possible, (absence, x) => absence | x.Absence)
                : Absence.None,
        };
    }

    /// <summary>
    /// The call as a command of a mutation (110), whose function gives nothing; null after reporting why there is none.
    /// </summary>
    public DatabaseCallExpr? Command(FunctionExpression call) =>
        Resolve(call) is { } function && TranslateCall(call, function) is var (sql, _) ? sql : null;

    // What is sent for the call, and its arguments; null after reporting what is wrong with them.
    private (DatabaseCallExpr Sql, IReadOnlyList<Operand> Arguments)? TranslateCall(
        FunctionExpression call,
        DatabaseFunction function
    )
    {
        var written = call.Written;

        if (!TakesAsMany(call, function.Parameters.Count))
        {
            return null;
        }

        var arguments = call
            .Arguments.Select((x, i) => Argument(x, function.Parameters[i], written))
            .OfType<Operand>()
            .ToList();

        if (arguments.Count != function.Parameters.Count)
        {
            return null;
        }

        site.Called.Add(function, written);

        var sql = new DatabaseCallExpr(
            function,
            new EquatableArray<SqlExpr>([.. arguments.Select(x => x.Sql)])
        );

        return (sql, arguments);
    }

    // The body, with what the call gives where it reads a parameter.
    private Operand? Written(FunctionExpression call, FunctionInModule called)
    {
        var function = called.Function;
        var judged = site.Judged(called);

        if (judged is not { IsBroken: false, ResultType: { } type })
        {
            site.Called.AddRefused();

            return null;
        }

        if (
            !TakesAsMany(call, function.Parameters.Count)
            || Arguments(call, function, judged) is not { } arguments
        )
        {
            return null;
        }

        return Body(called, judged, type, arguments, call.Location) is { } result
            ? FunctionBodyScope.Named(result, type, result.Absence)
            : null;
    }

    /// <summary>
    /// A member that an extension computes of a value (106): its body, with the value where it reads <c>this</c>.
    /// </summary>
    /// <param name="read">Reads the value; null after reporting why there is none.</param>
    /// <param name="name">The member, which some type is extended with.</param>
    /// <param name="location">Where it is named.</param>
    /// <param name="otherwise">What the name means where the type of the value is not extended with it.</param>
    public Operand? Member(
        System.Func<Operand?> read,
        string name,
        LocationInfo location,
        System.Func<Operand, Operand?> otherwise
    )
    {
        // It is told as soon as the value is read: where that is then refused, the unit may be planned again with what is
        // known of it.
        Operand? ReadAndTell()
        {
            var value = read();

            if (value is not null)
            {
                TellMemberOf(value, name, location);
            }

            return value;
        }

        var receiver = scope.ReadOnce(
            name,
            ReadAndTell,
            reason =>
                scope.Report(
                    DiagnosticDescriptors.ArgumentNotHeld,
                    location,
                    NotHeld(name, WrittenFunction.This, reason)
                ),
            x => WritesAgain(x, name)
        );

        if (receiver is null)
        {
            return null;
        }

        return MemberOf(receiver, name) is { } member
            ? OfAnExtension(member, receiver, location)
            : otherwise(receiver);
    }

    private bool WritesAgain(Operand receiver, string name) =>
        MemberOf(receiver, name) is { } member
        && site.Judged(member).WritesOfThis(receiver.IsWrittenAsOptional) > 1;

    private void TellMemberOf(Operand receiver, string name, LocationInfo location)
    {
        if (scope.IsOwnText && MemberOf(receiver, name) is { } member)
        {
            site.Called.AddMember(new ReadMember(location, member));
        }
    }

    private FunctionInModule? MemberOf(Operand receiver, string name) =>
        receiver.Key is null
            ? site.Functions.Written.Members.Find(receiver.Type, receiver.ScalarName, name)
            : null;

    private Operand? OfAnExtension(FunctionInModule member, Operand receiver, LocationInfo location)
    {
        var function = member.Function;
        var judged = site.Judged(member);

        scope.SaysMember(location, function);

        if (judged is not { IsBroken: false, ResultType: { } type })
        {
            site.Called.AddRefused();

            return null;
        }

        var self = FunctionBodyScope.Named(receiver, receiver.Type, Absence.None) with
        {
            Scalar = function.Extends!.Scalar,
        };

        var arguments = new Dictionary<string, Operand> { [WrittenFunction.This] = self };

        if (Body(member, judged, type, arguments, location) is not { } result)
        {
            return null;
        }

        var value = judged.IsGuarded(receiver.IsWrittenAsOptional)
            ? result with
            {
                Sql = new GuardedExpr(self.Sql, result.Sql),
            }
            : result;

        return FunctionBodyScope.Named(value, type, receiver.Absence | result.Absence) with
        {
            IsBody = true,
        };
    }

    /// <summary>
    /// A member that an extension computes of a row (106): its body, with the row where it reads <c>this</c>.
    /// </summary>
    /// <param name="member">The member, which the entity of the row has.</param>
    /// <param name="row">The row, in the scope of the read.</param>
    /// <param name="canBeMissing">Whether there may be no such row.</param>
    /// <param name="name">What the member is read by, which ends in its name.</param>
    public Operand? MemberOfRow(
        FunctionInModule member,
        BodyRow row,
        bool canBeMissing,
        NameExpression name
    )
    {
        var judged = site.Judged(member);
        var location = name.Segments[name.Segments.Count - 1].Location;

        // What a body reads is told of the body, where that is judged.
        if (!name.IsOfBody)
        {
            scope.SaysMember(location, member.Function);
            site.Called.AddMember(new ReadMember(location, member));
        }

        if (judged is not { IsBroken: false, ResultType: { } type })
        {
            site.Called.AddRefused();

            return null;
        }

        // The one place that says whether a read is of the column that the table keeps (116) or of the body.
        if (scope.KeptColumnOf(row.Name, member.Function.MemberName) is { } column)
        {
            return FunctionBodyScope.Named(
                new Operand(column, type),
                type,
                Absence.If(canBeMissing || judged.ResultCanBeNull)
            ) with
            {
                IsBody = true,
            };
        }

        if (Body(member, judged, type, NoArguments, location, row) is not { } result)
        {
            return null;
        }

        var value = judged.IsGuarded(canBeMissing) ? Guarded(result, row) : result;

        return value is null
            ? null
            : FunctionBodyScope.Named(
                value,
                type,
                canBeMissing ? result.Absence | Absence.Possible : result.Absence
            ) with
            {
                IsBody = true,
            };
    }

    // The value where the row is there, and none where it is not.
    private Operand? Guarded(Operand value, BodyRow row) =>
        scope.PresenceOfRow(row.Name) is { } presence
            ? value with
            {
                Sql = new GuardedExpr(presence.Sql, value.Sql),
            }
            : null;

    private Operand? Body(
        FunctionInModule called,
        FunctionJudgement judged,
        GoodbType type,
        IReadOnlyDictionary<string, Operand> arguments,
        LocationInfo location,
        BodyRow? row = null
    )
    {
        var function = called.Function;
        var problems = new List<DiagnosticInfo>();

        var body = new FunctionBodyScope(
            scope,
            site with
            {
                Unit = function.Name,
                Module = called.Module,
            },
            function,
            arguments,
            problems
        )
        {
            Row = row,
            Absences = judged.Absences,
        };

        var result = body.Read(judged.ReadsOf, type);

        // The body was judged, so what is wrong now is of what this call gives. A warning was told in the body.
        foreach (
            var problem in problems.Where(x =>
                x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error
            )
        )
        {
            scope.Report(problem.Descriptor, location, [.. problem.MessageArgs]);
        }

        if (result is null)
        {
            return null;
        }

        site.Called.Add(judged.Unavailable);

        var absence =
            judged.ResultCanBeNull
                ? arguments.Values.Aggregate(
                    result.Absence | Absence.Possible,
                    (all, x) => all | x.Absence
                )
            : judged.IsResultShownToBeThere ? Absence.Shown
            : Absence.None;

        return result with
        {
            Absence = absence,
        };
    }

    // By the names of the parameters that the body reads; null after reporting what is wrong with any of them.
    private Dictionary<string, Operand>? Arguments(
        FunctionExpression call,
        WrittenFunction function,
        FunctionJudgement judged
    )
    {
        var arguments = new Dictionary<string, Operand>();
        var areTaken = true;

        for (var i = 0; i < function.Parameters.Count; i++)
        {
            var parameter = function.Parameters[i];
            var argument = call.Arguments[i];
            var reads = judged.ReadsOf(parameter.Name);

            if (reads == 0)
            {
                areTaken &= scope.AcceptsUnread(() => Argument(argument, parameter, call.Written));
            }
            else if (ArgumentOfBody(call, argument, parameter, reads) is { } value)
            {
                arguments[parameter.Name] = value;
            }
            else
            {
                areTaken = false;
            }
        }

        return areTaken ? arguments : null;
    }

    // Whatever is given, the body reads a value of the type of the parameter.
    private Operand? ArgumentOfBody(
        FunctionExpression call,
        Expression argument,
        FunctionParameter parameter,
        int reads
    )
    {
        var value =
            reads == 1
                ? Argument(argument, parameter, call.Written)
                : scope.ReadOnce(
                    parameter.Name,
                    () => Argument(argument, parameter, call.Written),
                    reason =>
                        scope.Report(
                            DiagnosticDescriptors.ArgumentNotHeld,
                            argument.Location,
                            NotHeld(call.Written, parameter.Name, reason)
                        )
                );

        if (value is null)
        {
            return null;
        }

        var absence = parameter.TakesNull ? Absence.Possible | value.Absence : Absence.None;

        return FunctionBodyScope.Named(value, GoodbType.From(parameter.DslType), absence);
    }

    private bool TakesAsMany(FunctionExpression call, int count)
    {
        if (call.Arguments.Count == count)
        {
            return true;
        }

        Refuse(
            call.Location,
            call.Written,
            $"it takes {Count(count)}, and {call.Arguments.Count} {(call.Arguments.Count == 1 ? "is" : "are")} given"
        );

        return false;
    }

    // Null without a word for a declaration that was refused.
    private DatabaseFunction? Resolve(FunctionExpression call)
    {
        var module = call.Library ?? site.Module;

        if (site.Functions.Find(module, call.Name) is { } function)
        {
            if (!function.IsBroken)
            {
                return function;
            }

            site.Called.AddRefused();

            return null;
        }

        var elsewhere = site.Functions.ModulesDeclaring(call.Name);

        var advice =
            elsewhere.Count > 0 ? $"; write '{elsewhere[0]}.{call.Name}(…)'"
            : LanguageFunctions.Find(call.Name) is { } ofLanguage
                ? $"; that of the language is '{ofLanguage.Qualified}(…)'"
            : string.Empty;

        scope.Report(
            DiagnosticDescriptors.UnknownFunction,
            call.Location,
            site.Unit,
            call.Written,
            advice
        );

        return null;
    }

    private Operand? Argument(Expression argument, FunctionParameter parameter, string function)
    {
        var type = GoodbType.From(parameter.DslType);
        var operand = Value(argument, type);

        if (operand is null)
        {
            return null;
        }

        if (operand.Type.MixesInstantWith(type))
        {
            scope.Mixed(
                operand,
                new Operand(operand.Sql, type) { Input = parameter.Name },
                argument.Location
            );

            return null;
        }

        if (!operand.Type.ConvertsTo(type))
        {
            Refuse(
                argument.Location,
                function,
                $"'{parameter.Name}' is a {parameter.DslType} and this value is a {operand.TypeName}, which C# does not convert without a cast"
            );

            return null;
        }

        if (operand.CanBeNull && !parameter.TakesNull)
        {
            Refuse(
                argument.Location,
                function,
                $"'{parameter.Name}' takes no null, and this value can be null; give one for it with '??'"
            );

            return null;
        }

        return operand with
        {
            Sql = ArithmeticTranslator.Widened(operand, type),
        };
    }

    private Operand? Value(Expression argument, GoodbType type) =>
        ValueCollectionType.Of(type.Name) is { Kind: ReferenceKind.List } list
        && argument.Unwrapped is ParameterExpression parameter
        && scope.IsListOf(parameter.Name, list.Element)
            ? ListOfTheUnit(parameter, type)
            : translator.Value(argument, type);

    // Elsewhere it is read after 'in' alone, and here as the collection that the function takes.
    private Operand? ListOfTheUnit(ParameterExpression parameter, GoodbType type) =>
        scope.ListParameter(parameter) is { } values ? values with { Type = type } : null;

    private void Refuse(LocationInfo location, string function, string problem) =>
        scope.Report(
            DiagnosticDescriptors.FunctionArguments,
            location,
            site.Unit,
            function,
            problem
        );

    private static string Count(int count) => count == 1 ? "1 argument" : $"{count} arguments";
}
