using System.Collections.Generic;
using System.Linq;

namespace Goodb.Language.Tests.Replay.Model;

internal sealed class ModuleObject
{
    public required string Name { get; set; }

    public string? Schema { get; set; }

    public bool IsKept { get; set; }

    public string DatabaseSchema => Schema ?? Name;
}

internal sealed class EntityObject
{
    // Those that a rule names and that the entity does not have yet.
    private readonly List<MemberObject> _promised = [];

    public required ModuleObject Module { get; set; }

    public required string Name { get; set; }

    public string? Table { get; set; }

    public string? Schema { get; set; }

    public bool IsKept { get; set; }

    public bool IsDropped { get; set; }

    public List<MemberObject> Members { get; } = [];

    public List<RuleObject> Rules { get; } = [];

    public string QualifiedName => $"{Module.Name}.{Name}";

    public string TableName => Table ?? Name.ToLowerInvariant();

    public string SchemaName => Schema ?? Module.DatabaseSchema;

    public MemberObject Live(string name) => Members.Single(x => x.Name == name && !x.IsKept);

    public MemberObject Named(string name)
    {
        var found =
            Members.FirstOrDefault(x => x.Name == name)
            ?? _promised.FirstOrDefault(x => x.Name == name);

        if (found is null)
        {
            found = new MemberObject { Name = name };
            _promised.Add(found);
        }

        return found;
    }

    // A new member, which is the one that was promised under its name.
    public MemberObject Arrive(string name)
    {
        var member = new MemberObject { Name = name };
        Members.Add(member);
        Adopt(member);

        return member;
    }

    public void Adopt(MemberObject member)
    {
        foreach (var promised in _promised.Where(x => x.Name == member.Name).ToList())
        {
            _promised.Remove(promised);

            foreach (var rule in Rules)
            {
                var at = rule.Over.IndexOf(promised);

                if (at >= 0)
                {
                    rule.Over[at] = member;
                }
            }
        }
    }

    public MemberObject Kept(string name) => Members.Single(x => x.Name == name && x.IsKept);

    // A kept column stays where it was; a live one is where its declaration says.
    public string ColumnOf(MemberObject member) =>
        member.IsKept
            ? member.KeptColumn!
            : member.Column ?? (member.IsReference ? member.Name + "_id" : member.Name);

    public string NameOf(RuleObject rule)
    {
        if (rule.Name is { } written)
        {
            return written;
        }

        var columns = string.Join("_", rule.Over.Select(ColumnOf));

        return rule.Kind switch
        {
            RuleKind.Primary => TableName + "_pkey",
            RuleKind.Unique => $"{TableName}_{columns}_key",
            _ => $"{TableName}_{columns}_derived",
        };
    }
}

internal sealed class MemberObject
{
    public required string Name { get; set; }

    public string? Column { get; set; }

    public bool IsReference { get; set; }

    // None while it waits for an entity of the name it was written with.
    public EntityObject? Target { get; set; }

    public string? Waits { get; set; }

    public bool IsKept { get; set; }

    public string? KeptColumn { get; set; }

    public List<string> KeptUniques { get; } = [];
}

internal enum RuleKind
{
    Unique,
    Primary,
    Check,
    OfOneMember,
}

internal sealed class RuleObject
{
    public required RuleKind Kind { get; init; }

    public required List<MemberObject> Over { get; init; }

    public string? Name { get; init; }

    // The member it is written on, when it is one of a member.
    public MemberObject? Owner { get; init; }

    public bool IsOver(MemberObject member) => Over.Count == 1 && Over[0] == member;
}
