using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// ORM371 for the names of the members that extensions compute (106), which only the files of a project together show to
/// be taken: an extension serves the whole project.
/// </summary>
internal static class ComputedMemberNameRules
{
    private const string Taken = "a computed member";

    public static IEnumerable<DiagnosticInfo> Problems(IReadOnlyList<SchemaModel> schemas)
    {
        var members = ProjectFunctions
            .InOrder(schemas)
            .SelectMany(Members)
            .Where(x => !x.Function.IsOfRows)
            .ToList();

        if (members.Count == 0)
        {
            return [];
        }

        var byName = members.ToLookup(x => x.Function.MemberName, System.StringComparer.Ordinal);

        return members
            .Select(x => (Member: x, Holder: HolderOf(x, byName, schemas)))
            .Where(x => x.Holder is not null)
            .Select(x => Problem(x.Member.Function, x.Holder!))
            .Concat(ScalarsOfSeveralModules(schemas));
    }

    /// <summary>The members of the extensions of a file, two of one name both.</summary>
    public static IEnumerable<FunctionInModule> Members(SchemaModel schema) =>
        schema
            .TypeExtensions.SelectMany(x => x.Members)
            .Select(x => new FunctionInModule(schema.ModuleName, x));

    // Each of two members of one name is told, since either may be the one to change.
    private static string? HolderOf(
        FunctionInModule declared,
        ILookup<string, FunctionInModule> byName,
        IReadOnlyList<SchemaModel> schemas
    )
    {
        var member = declared.Function;
        var type = member.Extends!;
        var name = member.MemberName;

        if (IsOfTheLanguage(type.Base, name))
        {
            return $"a {type.Base} has '{name}' by itself";
        }

        var other = byName[name]
            .FirstOrDefault(x => !ReferenceEquals(x, declared) && IsReadOfOne(x, declared));

        if (other is not null)
        {
            return other.Function.Extends!.Name == type.Name
                ? $"another member of '{type.Name}' has it"
                : $"'{other.Function.Name}' is a member of the same values";
        }

        if (LanguageFunctions.Find(name) is { } function && TakesAlone(function, type.Base))
        {
            return TakenByFunction(name, "language", type.Base);
        }

        var takesIt = schemas
            .Where(x => x.ModuleName == declared.Module)
            .SelectMany(FunctionDeclaration.In)
            .Any(x => x.Name == name && TakesAlone(x, type.Base));

        return takesIt ? TakenByFunction(name, "module", type.Base) : null;
    }

    private static string TakenByFunction(string name, string owner, string type) =>
        $"'{name}(…)' is a function of the {owner} that takes one {type}, and a name is never both a function and a member; give the member another name";

    // A value of a scalar has the members of its base too.
    private static bool IsReadOfOne(FunctionInModule one, FunctionInModule other)
    {
        var first = one.Function.Extends!;
        var second = other.Function.Extends!;

        return first.Name == second.Name
            || first.Base == second.Base && first.IsScalar != second.IsScalar;
    }

    private static bool IsOfTheLanguage(string type, string name) =>
        MethodCatalog.PropertiesOf(type).Any(x => x.Name == name)
        || name == MethodCatalog.Length && type is "String" or "Bytes";

    private static bool TakesAlone(LanguageFunction function, string type) =>
        function.Parameters is [{ Type: { } taken }]
        && taken.Split(' ', '|').Contains(type, System.StringComparer.Ordinal);

    private static bool TakesAlone(FunctionDeclaration function, string type)
    {
        var parameters = function.OfTheDatabase?.Parameters ?? function.Written!.Parameters;

        return parameters.Count == 1 && parameters[0].DslType == type;
    }

    // A value knows its scalar by the name alone, so which of two it is of is not known where it is read.
    private static IEnumerable<DiagnosticInfo> ScalarsOfSeveralModules(
        IReadOnlyList<SchemaModel> schemas
    )
    {
        var modules = schemas
            .SelectMany(x => x.Scalars.Select(scalar => (Scalar: scalar, x.ModuleName)))
            .Distinct()
            .ToLookup(x => x.Scalar, x => x.ModuleName, System.StringComparer.Ordinal);

        return schemas
            .SelectMany(x => x.TypeExtensions)
            .Where(x => x.Type.IsScalar && modules[x.Type.Name].Skip(1).Any())
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.InvalidFunctionDeclaration,
                x.Type.Location,
                new EquatableArray<string>([
                    $"Extension of '{x.Type.Name}'",
                    $"the modules {string.Join(", ", modules[x.Type.Name].OrderBy(y => y, System.StringComparer.Ordinal))} each declare a scalar of that name, and a value does not say of which it is; give one of them another name",
                ])
            ));
    }

    private static DiagnosticInfo Problem(WrittenFunction member, string holder) =>
        new(
            DiagnosticDescriptors.FunctionNameTaken,
            member.Location,
            new EquatableArray<string>([member.Name, Taken, holder])
        );
}
