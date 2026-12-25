# Feature Specification: Unit Groups

**Feature Branch**: `022-unit-groups`

**Created**: 2026-12-24

**Status**: Implemented

**Input**: "An optional way to group units in the language, so that `group products { query by_id(…) … }` is called as
`session.Products.ById(…)`."

## Context

Every generated method extends `ISession`. As a module grows, the list after `session.` holds every unit of every module in scope, and
two units that are about different things cannot share a short name.

```goodbql
group products {
  query by_id(id: Int) {
    from p in Product
    where p.id == id
    select p
  }

  mutation rename(id: Int, name: String) {
    update Product p
    where p.id == id
    set { p.name = name }
  }
}
```

```csharp
await session.Products.Rename(3, "Syrup");
```

## Requirements

- **FR-001**: `group <name> { … }` MUST accept `query` and `mutation` units. It groups units, not types: entities and scalars stay
  outside it.
- **FR-002**: The group name is snake_case, because it becomes a property of the session (`products` → `session.Products`). Any other
  form is a build error (ORM052).
- **FR-003**: Groups have one level. A group inside a group is a build error (ORM051).
- **FR-004**: The same group MAY appear in several files of the same folder and module; each file adds its units to it. Another folder
  or module is another namespace, so another group.
- **FR-005**: A group MUST be a `readonly partial struct <Name>Group` that holds only the session, reached through an extension property
  of `ISession` declared once per namespace in `<Module>Groups`. Calling through it allocates nothing more than calling the session.
- **FR-006**: A group is a view of the session. Its units take part in the open transaction (017), whether reached from the session or
  from the transaction's session, and follow the same rule of one operation at a time.
- **FR-007**: A result type the generator declares for a unit of a group carries the group's name: `ProductsInCategoryResult`.
- **FR-008**: A group exposes its session as `Session`, so that user code can add members to it with an extension block.
- **FR-009**: Without `group`, the generated code MUST NOT change.
- **FR-010**: These cases MUST be build errors of their own, before the C# compiler reports them in terms of generated code:

  | Code | Case |
  |---|---|
  | ORM053 | A group and a unit outside any group have the same C# name |
  | ORM054 | A type generated for groups (`<Name>Group`, `<Module>Groups`) has the name of an entity, or a group has the name of `<Module>Groups` |
  | ORM055 | A group is named like a member of the session, which would hide it (`dialect`) |
  | ORM056 | A unit of a group is named `session`, like a member of `object` (`to_string`, `get_type`, …) or like the group's own type |
  | ORM057 | Two units of a group have the same C# name, in any of its files |

- **FR-011**: A group named like an entity (`group product` with `entity Product`) is allowed.

## Limits

- Two modules may each declare `group products`. Importing both namespaces makes `session.Products` ambiguous (CS9286). Import one, or
  name the other group's type: `using CatalogProducts = Catalog.ProductsGroup;` and `new CatalogProducts(session)`. The generator cannot
  know which namespaces a file imports, so this is not a build error of the module.
- `default(ProductsGroup)` has no session, and its units throw `NullReferenceException`, like any uninitialized struct.
- A result type name joins the group's and the unit's, so a unit `products_by_id` outside a group and a unit `by_id` of `group products`
  both declare `ProductsByIdResult`, which the C# compiler refuses (CS0101). So do a unit `by_id` of `group products` and a unit `id`
  of `group products_by`.
- The errors ORM053 to ORM057 name the group and the unit, and point at the start of the file.
- A group with no units in any file of its namespace declares nothing, so there is no `session.<Name>`.
- Builders and named shapes do not exist yet. When they do, a group will still hold units only as far as C# names go.
