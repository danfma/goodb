using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Names;

/// <summary>
/// What a parser of one file says of the names it reads. Of the declarations it keeps those that hold for a whole unit:
/// the parameters, the bindings and the row of a command. Those of a query are in the <see cref="NamesInScope"/> of the
/// parser, and end with it.
/// </summary>
/// <param name="index">Where the names go.</param>
/// <param name="filePath">The file that is read.</param>
/// <param name="module">Its module, whose types its names mean.</param>
internal sealed class ParserNames(NameIndex index, string filePath, string module)
{
    private readonly Dictionary<string, (NameKind Kind, LocationInfo At)> _declared = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<string, string> _entities = new(System.StringComparer.Ordinal);

    public NameIndex Index => index;

    /// <summary>A name of what is not used by its name alone, as a unit or a module.</summary>
    public void Declare(Token name, NameKind kind) =>
        index.Declare(TokenLocation.Of(filePath, name), name.Text, kind);

    /// <summary>A session value that the module declares (041).</summary>
    public void DeclaresSessionValue(Token name) =>
        index.DeclaresSessionValue(TokenLocation.Of(filePath, name), name.Text, module);

    /// <summary>A use of a session value of the module, as <c>session.name</c>.</summary>
    public void SessionValue(Token name) =>
        index.SessionValue(TokenLocation.Of(filePath, name), name.Text, module);

    /// <summary>A use of a session value of another module, as <c>module.session.name</c> (123).</summary>
    public void SessionValue(Token writtenModule, Token name)
    {
        index.Qualifier(TokenLocation.Of(filePath, writtenModule), writtenModule.Text);
        index.SessionValue(TokenLocation.Of(filePath, name), name.Text, writtenModule.Text);
    }

    /// <summary>A name that later uses in the same unit mean, as that of a parameter.</summary>
    public void Introduce(Token name, NameKind kind)
    {
        _declared[name.Text] = (kind, TokenLocation.Of(filePath, name));
        Declare(name, kind);
    }

    /// <summary>As the other overload, for the alias of a row of <paramref name="entity"/>.</summary>
    public void Introduce(Token alias, NameKind kind, string entity)
    {
        _entities[alias.Text] = entity;
        Introduce(alias, kind);

        if (entity.Length > 0)
        {
            Describe(alias, entity);
        }
    }

    /// <summary>Says that <paramref name="name"/> is declared by the tokens from the first to the last.</summary>
    public void Covers(Token name, Token first, Token last)
    {
        var end = last.Start + last.Length;

        if (end > first.Start)
        {
            index.Covers(
                TokenLocation.Of(filePath, name),
                new TextSpan(first.Start, end - first.Start)
            );
        }
    }

    /// <summary>Says that what <paramref name="name"/> declares reaches from the first token to the last.</summary>
    public void Encloses(Token name, Token first, Token last)
    {
        var end = last.Start + last.Length;

        if (end > first.Start)
        {
            index.Encloses(
                TokenLocation.Of(filePath, name),
                new TextSpan(first.Start, end - first.Start)
            );
        }
    }

    /// <summary>Says that <paramref name="name"/> is given a value.</summary>
    public void Assigns(Token name) => index.Assigns(TokenLocation.Of(filePath, name));

    /// <summary>Says the type of what <paramref name="name"/> declares.</summary>
    public void Describe(Token name, string type) =>
        index.Describe(TokenLocation.Of(filePath, name), type);

    /// <summary>A member written after the alias of a row, as <c>u.name</c>.</summary>
    public void MemberAfter(string alias, Token member, NamesInScope scope)
    {
        if (EntityOf(alias, scope) is { } entity)
        {
            MemberOf(entity, TokenLocation.Of(filePath, member), member.Text);
        }
    }

    /// <summary>A part of a reference written after the alias of a row, as <c>s.enrollment.id</c> (040).</summary>
    public void ReferencePartAfter(string alias, string reference, Token part, NamesInScope scope)
    {
        if (EntityOf(alias, scope) is { } entity)
        {
            ReferencePartOf(entity, reference, TokenLocation.Of(filePath, part), part.Text);
        }
    }

    private string? EntityOf(string alias, NamesInScope scope) =>
        scope.Find(alias) is { } row ? row.Entity
        : _entities.TryGetValue(alias, out var written) ? written
        : null;

    /// <summary>
    /// A use of what <see cref="Introduce(Token, NameKind)"/> declared, or before it of a name of the query; nothing
    /// when neither has the name.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="scope">The names of the query, where one of them may stand.</param>
    public void Use(Token name, NamesInScope? scope = null) =>
        Use(name.Text, TokenLocation.Of(filePath, name), scope);

    public void Use(string name, LocationInfo location, NamesInScope? scope)
    {
        if (scope?.Find(name) is { } ofQuery)
        {
            // 'this' of a row (106) is a word, which nothing declares.
            if (ofQuery is { Origin: NameOrigin.Row, Location: null })
            {
                return;
            }

            var kind = ofQuery.Origin switch
            {
                NameOrigin.Let => NameKind.Let,
                NameOrigin.Group => NameKind.GroupAlias,
                _ => NameKind.RowAlias,
            };

            index.Add(location, name, kind, ofQuery.Location);
        }
        else if (_declared.TryGetValue(name, out var declared))
        {
            index.Add(location, name, declared.Kind, declared.At);
        }
    }

    /// <summary>A word that no file declares.</summary>
    public void Word(Token word, NameKind kind) =>
        index.Add(TokenLocation.Of(filePath, word), word.Text, kind);

    public void Word(LocationInfo location, string written, NameKind kind) =>
        index.Add(location, written, kind);

    /// <summary>A name of a type, which may be of another file.</summary>
    public void Type(Token name)
    {
        var written = QualifiedTypeName.Parse(name.Text);

        if (written.Module is not { } qualifier)
        {
            index.Type(TokenLocation.Of(filePath, name), name.Text, module);

            return;
        }

        // The module and the name are two names of one token: each is where it stands.
        var before = name.Length - written.Name.Length;

        var named = name with
        {
            Start = name.Start + before,
            Column = name.Column + before,
            Length = written.Name.Length,
        };

        index.Qualifier(
            TokenLocation.Of(filePath, name with { Length = qualifier.Length }),
            qualifier
        );

        index.Type(TokenLocation.Of(filePath, named), name.Text, module);
    }

    /// <summary>A name of a member of an entity, which may be of another file.</summary>
    public void MemberOf(string entity, LocationInfo location, string written) =>
        index.MemberOf(location, written, module, entity);

    /// <summary>A member of <paramref name="entity"/> at a place that names something else first (086).</summary>
    public void SecondMemberOf(string entity, LocationInfo location, string written) =>
        index.SecondMemberOf(location, written, module, entity);

    /// <summary>A part of a reference's target key on <paramref name="entity"/> (040).</summary>
    public void ReferencePartOf(
        string entity,
        string reference,
        LocationInfo location,
        string written
    ) => index.ReferencePart(location, written, module, entity, reference);

    /// <summary>
    /// What follows the name of a member in a condition of the schema: a part of a reference (096), or else what a value
    /// has of its own.
    /// </summary>
    public void PartInConditionOf(
        string entity,
        string member,
        LocationInfo location,
        string written
    ) => index.ReferencePart(location, written, module, entity, member, NameKind.BuiltinMember);

    /// <summary>Captures the names in scope before entering a nested block (070).</summary>
    public ScopeSnapshot Snapshot() =>
        new(
            new Dictionary<string, (NameKind Kind, LocationInfo At)>(
                _declared,
                System.StringComparer.Ordinal
            ),
            new Dictionary<string, string>(_entities, System.StringComparer.Ordinal)
        );

    /// <summary>Restores the names in scope after leaving a nested block (070).</summary>
    public void Restore(ScopeSnapshot snapshot)
    {
        _declared.Clear();

        foreach (var entry in snapshot.Declared)
        {
            _declared[entry.Key] = entry.Value;
        }

        _entities.Clear();

        foreach (var entry in snapshot.Entities)
        {
            _entities[entry.Key] = entry.Value;
        }
    }

    /// <summary>A call of a function of the database, of the module that is written before it or of this one.</summary>
    public void Function(Token? writtenModule, Token name) =>
        index.Function(
            TokenLocation.Of(filePath, name),
            name.Text,
            writtenModule?.Text ?? module,
            writtenModule is { } written ? TokenLocation.Of(filePath, written) : null
        );

    /// <summary>Forgets the names of a unit, which the next one may give to something else.</summary>
    public void EndUnit()
    {
        _declared.Clear();
        _entities.Clear();
    }

    internal sealed record ScopeSnapshot(
        Dictionary<string, (NameKind Kind, LocationInfo At)> Declared,
        Dictionary<string, string> Entities
    );
}
