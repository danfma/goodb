namespace Goodb.SourceGeneration.Names;

/// <summary>What a name does with what it names.</summary>
internal enum NameAccess
{
    /// <summary>Neither: a type, a unit, a module, or the declaration of a member.</summary>
    Text,
    Read,
    Write,
}

/// <summary>Says whether a name reads, writes, or merely names what it refers to (039).</summary>
internal static class NameAccesses
{
    /// <summary>What <paramref name="name"/> does with what it names.</summary>
    public static NameAccess Of(Name name, NameIndex names)
    {
        var isValue =
            name.Kind
            is NameKind.Parameter
                or NameKind.Let
                or NameKind.Binding
                or NameKind.RowAlias
                or NameKind.GroupAlias;

        var isDeclaration = name.Location == name.Declaration;

        if (names.IsAssigned(name.Location) || (isValue && isDeclaration))
        {
            return NameAccess.Write;
        }

        var holdsValue =
            isValue
            || name.Kind
                is NameKind.Member
                    or NameKind.GroupKey
                    or NameKind.ResultMember
                    or NameKind.SessionValue;

        return holdsValue && !isDeclaration ? NameAccess.Read : NameAccess.Text;
    }
}
