namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Whether a member of a value type takes a constraint: its kind, and the values written in it. The rules of types are
/// those of the schema, which knows the parser and is not known by it.
/// </summary>
internal delegate bool ConstraintAcceptance(ConstraintModel constraint, PropertyModel member);
