using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The function that the module declares by the name, if any.</summary>
internal delegate DatabaseFunction? FunctionLookup(string module, string name);

/// <summary>
/// The functions of the database that the column defaults of a module call (066): its own, written without a module,
/// and those of other modules (072).
/// </summary>
/// <param name="Module">The name of the module.</param>
/// <param name="Find">The function that a module declares by a name, if any.</param>
internal readonly record struct DeclaredFunctions(string Module, FunctionLookup Find)
{
    /// <summary>The call that the <c>@default</c> of <paramref name="member"/> writes, or null.</summary>
    public DatabaseCallExpr? CallOf(PropertyModel member) => DefaultCall.Of(member, this).Sql;

    /// <summary>Those that the file was given, its own and the called ones of other modules.</summary>
    public static DeclaredFunctions Of(SchemaModel file) =>
        new(
            file.ModuleName,
            (module, name) =>
                module == file.ModuleName
                    ? file.ModuleFunctions.FirstOrDefault(x => x.Name == name)
                    : file
                        .FunctionsOfOtherModules.FirstOrDefault(x =>
                            x.Module == module && x.Function.Name == name
                        )
                        ?.Function
        );
}
