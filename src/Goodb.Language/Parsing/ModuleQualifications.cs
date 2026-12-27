using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The modules that a unit writes in front of a name (049), of those that its file can name.</summary>
internal sealed class ModuleQualifications(ModuleNames names)
{
    private readonly HashSet<string> _written = new(System.StringComparer.Ordinal);

    public bool IsModule(string name) => names.Modules.Contains(name);

    public bool IsEntity(string module, string name) =>
        names.Entities.Contains(QualifiedTypeName.Join(module, name));

    public void Qualifies(string module) => _written.Add(module);

    public bool QualifiedBy(string module) => _written.Contains(module);

    public void Forget() => _written.Clear();
}
