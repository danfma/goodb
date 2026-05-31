# Contract: Authored DormantQL Surfaces (current syntax)

The `.dqls`/`.dql` files are the authoritative, current-syntax illustrations the project feeds to the
generator. Both modules live under `tests/Dormant.FunctionalTests/Domain/`. The sketches use only
constructs verified as implemented (see research.md D4–D6). Exact mutation/query parameter lists may
be refined during implementation as long as the coverage matrix holds.

> **Implementation deltas (authoritative = the committed `Domain/*.dqls`/`*.dql`).** During
> implementation three generator limits surfaced and the schema was adjusted accordingly:
> 1. **Multi-member `unique` targets value columns only** (a relationship/FK like `resource` is not a
>    valid `on (…)` target → ORM031). `Booking` gained a value `day: Int`; the constraint is
>    `unique on (day, slot) as bookings_day_slot_key`. The `resource` relationship is still exercised
>    by the to-one/to-many shapes and predicate navigation.
> 2. **Nested-in-nested collection shapes are unsupported** (generator throws). `resource_schedule`
>    is a single-level to-many (`bookings: { day, slot }`); participants are shown by a separate
>    single-level to-many query `booking_participants` (`b { slot, participants: { name } }`).
> 3. **`update` uses `set { … }`** and assignment RHS must be a parameter (no boolean literal):
>    `complete_todo(id, done)` sets `t.done = done`. Filtering a to-one by id uses navigation
>    (`where t.list.id == list`); inserts return the full entity.

---

## Todo — `tests/Dormant.FunctionalTests/Domain/todo.dqls`

```dql
module todo;

scalar TodoTitle extending String {
  constraint min_length(1);
  constraint max_length(200);
}

entity TodoList {
  id: Uuid { constraint primary; }
  name: String { constraint unique as todo_list_name_key; }
  items: Set<Todo>;
}

entity Todo {
  id: Uuid { constraint primary; }
  title: TodoTitle;
  position: Int { constraint check (position >= 0); }
  done: Bool;
  list: TodoList;
}
```

## Todo — `tests/Dormant.FunctionalTests/Domain/todo.dql`

```dql
module todo;

mutation create_list(id: Uuid, name: String) {
  insert TodoList l { l.id = id; l.name = name }
}

mutation create_todo(id: Uuid, title: String, position: Int, done: Bool, list: Uuid) {
  insert Todo t {
    t.id = id
    t.title = title
    t.position = position
    t.done = done
    t.list = list
  }
}

mutation complete_todo(id: Uuid) {
  update Todo t where t.id == id { t.done = true }
}

mutation delete_todo(id: Uuid) {
  delete Todo t where t.id == id
}

query todos_by_list(list: Uuid) {
  from Todo t
  where t.list == list
  order by t.position asc
  select t
}

query todo_titles(list: Uuid) {
  from Todo t
  where t.list == list
  select { t.id, t.title }
}

# To-many shape in one round-trip.
query list_with_items(id: Uuid) {
  from TodoList l
  where l.id == id
  select l {
    name,
    items: { title, done }
  }
}
```

---

## Scheduling — `tests/Dormant.FunctionalTests/Domain/scheduling.dqls`

```dql
module scheduling;

abstract entity Timestamped {
  created_at: DateTime;
  updated_at: DateTime;
  constraint check (created_at <= updated_at);
}

entity Resource extending Timestamped {
  id: Uuid { constraint primary; }
  name: String { constraint unique; }
  bookings: Set<Booking>;
}

entity Booking extending Timestamped {
  id: Uuid { constraint primary; }
  resource: Resource;
  slot: Int;
  start_at: DateTime;
  end_at: DateTime;
  participants: Set<Participant>;

  constraint unique on (resource, slot) as bookings_resource_slot_key;
  constraint check (start_at <= end_at);
}

entity Participant {
  id: Uuid { constraint primary; }
  booking: Booking;
  name: String;
}
```

## Scheduling — `tests/Dormant.FunctionalTests/Domain/scheduling.dql`

```dql
module scheduling;

mutation create_resource(id: Uuid, name: String, created_at: DateTime, updated_at: DateTime) {
  insert Resource r {
    r.id = id
    r.name = name
    r.created_at = created_at
    r.updated_at = updated_at
  }
}

mutation create_booking(
  id: Uuid, resource: Uuid, slot: Int,
  start_at: DateTime, end_at: DateTime, created_at: DateTime, updated_at: DateTime) {
  insert Booking b {
    b.id = id
    b.resource = resource
    b.slot = slot
    b.start_at = start_at
    b.end_at = end_at
    b.created_at = created_at
    b.updated_at = updated_at
  }
}

mutation add_participant(id: Uuid, booking: Uuid, name: String) {
  insert Participant p { p.id = id; p.booking = booking; p.name = name }
}

# Mutation-level `with` (mirrors conformance create_author_with_article): bind an inserted Booking,
# then insert a Participant whose `booking` FK flows from the bound booking id. Each binding is its
# own statement in the transaction; returns the participant id.
mutation book_with_participant(
  bid: Uuid, resource: Uuid, slot: Int, start_at: DateTime, end_at: DateTime,
  created_at: DateTime, updated_at: DateTime, pid: Uuid, pname: String) {
  with b = (insert Booking x {
    x.id = bid
    x.resource = resource
    x.slot = slot
    x.start_at = start_at
    x.end_at = end_at
    x.created_at = created_at
    x.updated_at = updated_at
  })
  insert Participant p {
    p.id = pid
    p.booking = b
    p.name = pname
  }
  returning p.id
}

# Relationship navigation in a predicate.
query bookings_by_resource_name(name: String) {
  from Booking b
  where b.resource.name == name
  select b
}

# To-one shape.
query booking_card(id: Uuid) {
  from Booking b
  where b.id == id
  select b {
    slot,
    resource: { name }
  }
}

# Nested to-many within to-many, one round-trip.
query resource_schedule(id: Uuid) {
  from Resource r
  where r.id == id
  select r {
    name,
    bookings: {
      slot,
      participants: { name }
    }
  }
}

# Projection into a user-owned record (Clean-Arch boundary).
query booking_digest(id: Uuid) {
  from Booking b
  where b.id == id
  select { resourceName = b.resource.name, slot = b.slot }
    into Dormant.FunctionalTests.Domain.BookingDigest
}
```

```csharp
// tests/Dormant.FunctionalTests/Domain/BookingDigest.cs
namespace Dormant.FunctionalTests.Domain;

public sealed record BookingDigest(string ResourceName, int Slot);
```

---

## Infra contract

```csharp
// tests/Dormant.FunctionalTests/Infra/PostgresFixture.cs  — namespace Dormant.FunctionalTests.Infra
// Starts ONE postgres:16-alpine via Testcontainers, applies BOTH modules' schemas, exposes
// ISessionFactory. Shared at assembly scope (TUnit). Mirrors
// tests/Dormant.Providers.ConformanceTests/ProviderHarness.cs but PostgreSQL-only and single-shot:
//   var container = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();
//   await container.StartAsync();
//   await DormantPostgres.EnsureCreatedAsync(container.GetConnectionString());   // applies todo + scheduling
//   Factory = DormantPostgres.CreateSessionFactory(container.GetConnectionString());
```

## csproj contract

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
    <IsAotCompatible>false</IsAotCompatible>        <!-- Testcontainers/Npgsql/test host are not AOT -->
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <TestingPlatformDotnetTestSupport>true</TestingPlatformDotnetTestSupport>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="TUnit" />
    <PackageReference Include="Testcontainers.PostgreSql" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="../../src/Dormant.Provider.PostgreSql/Dormant.Provider.PostgreSql.csproj" />
    <ProjectReference
      Include="../../src/Dormant.SourceGeneration/Dormant.SourceGeneration.csproj"
      OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
  </ItemGroup>

  <ItemGroup>
    <AdditionalFiles Include="Domain/*.dqls" />     <!-- both modules; Domain/ folder → ...Domain.<Module> -->
    <AdditionalFiles Include="Domain/*.dql" />
  </ItemGroup>
</Project>
```
