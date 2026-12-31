namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// A function that the migrations declare in a module whose schema declares it no more, and that another module of the
/// schema declares as the same one of the database (072).
/// </summary>
/// <param name="Module">The module whose declaration is the former one.</param>
/// <param name="Name">The name of the function in that module.</param>
/// <param name="WasCalledByMember">Whether a member, an index or a view that the migrations give calls it.</param>
internal sealed record MovedFunction(string Module, string Name, bool WasCalledByMember);
