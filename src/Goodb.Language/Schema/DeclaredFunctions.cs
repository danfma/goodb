using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The function that the module declares by the name, if any.</summary>
internal delegate DatabaseFunction? FunctionLookup(string module, string name);

/// <summary>
/// The functions of the database that the column defaults (066) and the indexes (101) of a module call: its own, written without a module,
/// and those of other modules (072).
/// </summary>
/// <param name="module">The name of the module.</param>
/// <param name="find">The function that a module declares by a name, if any.</param>
internal sealed class DeclaredFunctions(string module, FunctionLookup find)
{
    public string Module => module;

    /// <summary>Those that are called and are written in GoodbQL (103), as <see cref="WrittenKey"/> names them.</summary>
    public IReadOnlyCollection<string> WrittenCalled { get; init; } = [];

    public FunctionLookup Find => find;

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
        )
        {
            WrittenCalled = file.WrittenFunctionsCalled,
        };

    public static string WrittenKey(string module, string name) => module + "." + name;
}
