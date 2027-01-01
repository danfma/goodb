using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The name of a view in the migrations (099). A view has no identity as an entity has, so who follows one from a
/// statement to the next follows its name, through <see cref="After"/>.
/// </summary>
internal readonly record struct ViewName
{
    private ViewName(string module, string name)
    {
        Module = module;
        Name = name;
    }

    public string Module { get; }

    public string Name { get; }

    /// <summary>The name that the view has once the module is renamed: another one where it is of that module.</summary>
    public ViewName After(RenameModule rename) =>
        Module == rename.From.Name ? new ViewName(rename.To.Name, Name) : this;

    /// <summary>Whether a table says that it is of this name (<c>CreateTableStatement.Entity</c>), as an external one does.</summary>
    public bool IsEntityOf(PhysicalTable table) => table.Declared.Entity == $"{Module}.{Name}";

    /// <param name="view">The name in a statement of the replay, which has its module.</param>
    public static ViewName Of(DeclarationName view) => From(view.Module, view.Name);

    public static ViewName Of(ResolvedView view) => From(view.Module, view.Model.Name);

    private static ViewName From(string? module, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(name);

        return new ViewName(module, name);
    }
}
