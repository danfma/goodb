using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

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

    /// <summary>Says the type of what <paramref name="name"/> declares.</summary>
    public void Describe(Token name, string type) =>
        index.Describe(TokenLocation.Of(filePath, name), type);

    /// <summary>A member written after the alias of a row, as <c>u.name</c>.</summary>
    public void MemberAfter(string alias, Token member, NamesInScope scope)
    {
        var entity =
            scope.Find(alias) is { } row ? row.Entity
            : _entities.TryGetValue(alias, out var written) ? written
            : null;

        if (entity is not null)
        {
            MemberOf(entity, TokenLocation.Of(filePath, member), member.Text);
        }
    }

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
            // Whether a lambda is over rows or values is known only to what resolves it, which says it then.
            if (ofQuery.Origin != NameOrigin.Lambda)
            {
                var kind = ofQuery.Origin == NameOrigin.Let ? NameKind.Let : NameKind.RowAlias;
                index.Add(location, name, kind, ofQuery.Location);
            }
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
    public void Type(Token name) => index.Type(TokenLocation.Of(filePath, name), name.Text, module);

    /// <summary>A name of a member of an entity, which may be of another file.</summary>
    public void MemberOf(string entity, LocationInfo location, string written) =>
        index.MemberOf(location, written, module, entity);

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
}
