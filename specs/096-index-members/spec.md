# Feature 096: What an index may name

An index (063) named whole members alone. It can name a part of a reference too (#143). A function over a member and nulls
that are the same are #203, and are not in the language yet.

## A part of a reference

```goql
entity Booking {
  id: Uuid @primary
  tenant_id: Uuid
  day: Date
  cancelled_at: DateTime?
  room: Room by (tenant_id shared, id)

  rules {
    index(room.id, day desc)
    unique(tenant_id, room.id, day, where: cancelled_at is null)
  }
}
```

- **FR-001**: `reference.part` is a member of `index(…)`, of `postgres::index(…)` and of `unique(…, where: …)`, with the
  meaning that it has in `unique` and `primary` (040): the columns that the reference holds for that part of its target,
  and no other. For a shared part it is the member of the owner that holds it. A part that is a composite reference has the
  columns of its own. `asc` and `desc` apply to each of them.
- **FR-002**: One step only. `a.b.c`, a part that the reference does not have and a part of what is no to-one reference are
  `ORM031`, as in a key.
- **FR-003**: A column is in the index once, at its first place (063). A name that adds no column is `ORM508`:
  `index(room, room.id)`, and `index(tenant_id, room.tenant_id)` where the reference shares it.
- **FR-004**: The derived name is made of the columns, as for a whole reference: `booking_room_id_day_idx`.
- **FR-005**: `matched by` finds a partial unique index by its columns, so `b.room.id` names it there.
- **FR-006**: `status`, `baseline`, `adopt` and `EnsureCreated` read columns, so an index that a database has over exactly
  one column of a reference is that index.
- **FR-007**: A migration writes the name as it is declared. The index follows a rename of the reference and of the part. It
  goes with the reference, and with a part that leaves the key of the reference. `create` tells one part from another, from the
  whole reference and from the same parts in another order, and removes and adds the index for each.
- **FR-008**: `index(room.tenant_id, day)` and `index(tenant_id, day)` are one index where the reference shares the part, and
  `create` says nothing of a change from one to the other. Where the same migration takes the part away, because the
  reference goes or stops sharing it, the index is written again under the name that stays. The same holds of a `unique`
  of the entity.

## Decided here

- `include:` takes members and no part, and says so (`ORM510`). The issue names the key of an index alone.
- `where:` reads the members of the entity, and since #290 a part of the key of a reference that the entity holds, as a
  `check` does: `room.id is not null` is the column of that part, with its type. Any other member of the target is still
  refused (`ORM509`, and `ORM132` in a `check`), and so is a second step. A part that an optional reference shares has no
  value without the reference, as in a query: it is read as `CASE WHEN room_id IS NOT NULL THEN tenant_id END`. A whole
  reference of several columns stays `ORM342`, which names a part to write. A `policy` reads no part.
- `ORM345` is not said of an index that names a whole reference that shares. It would be a new warning on schemas that
  build today, and an extra column in an index is no rule about the rows of the table that anybody refers to.
