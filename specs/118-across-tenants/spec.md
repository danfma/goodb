# Feature 118: a unique that is meant for all tenants

`ORM361` (041) warns of a `unique` that lacks the member that the policy compares. Some are so on purpose: a subdomain, the e-mail of
a login and the hash of a token are unique among all tenants, as they say which tenant it is. The only way out was to turn the
warning off for the whole project, and the next one, which is a mistake, was not seen (#419).

```goql
entity Shop {
  id: Uuid @primary
  tenant_id: Uuid
  subdomain: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    unique(subdomain, across_tenants: true)
  }
}
```

```sql
-- The same as without the word.
CONSTRAINT "shop_subdomain_key" UNIQUE ("subdomain")
```

## The rule

- **FR-001**: `across_tenants: true` turns `ORM361` off for the rule that has it, and for no other. Every rule that `ORM361` is told of
  takes it: a `unique` that is a constraint, one that is an index (with `where:`, a call, a computed member or
  `distinct_nulls: false`), and `postgres::no_overlap`. `index`, `primary` and `check` do not (`ORM109`).
- **FR-002**: It stands in `rules`, also over one member alone, where `unique(member)` by itself is `ORM623`. After a member,
  `@unique(across_tenants: true)` is `ORM624`, which writes the rule. A `scalar` does not take it
  (`ORM109`).
- **FR-003**: `across_tenants: false` is `ORM109`: it is what a rule without the word says. `@unique(across_tenants: false)` is that too, on a
  member and on a `scalar`.
- **FR-004**: The word where it silences nothing is `ORM706`, an error that says to take it away: in an entity without a policy, in a
  materialized view, and over the members that the policy compares.
- **FR-005**: The entity that has the table decides, as it does for `ORM361`, and the place is where the word was written. A trait or an abstract
  entity may declare the rule, the policy, or both. Where one entity that inherits the rule has a policy and another has none,
  `ORM706` names the second: the rule is then written in each entity, with the word and without it. What nobody inherits is not judged. Entities of
  one file that fail for the same reason are told once.
- **FR-006**: The message of `ORM361` shows both ways: with the member of the policy, or with the word. A member has the `@unique` of its
  `scalar` whatever the `rules` say, and a rule beside it, with the word or without it, leaves the warning: the message says to take it off the
  scalar first, and to write the rule in each entity.

## What does not change

- **FR-010**: The SQL, the derived name, `matched by`, `create`, `status` and the replay of the migrations are those of the rule without
  the word.
- **FR-011**: No `.goml` has it. A migration is written from what the database holds: `create` writes each rule anew from
  its members and options, so the word never reaches the file, and adding it to the schema or taking it away is no change. No policy is held
  against a `unique` in a replay, so there is nothing to silence there, and a
  rule with the word is refused with `ORM706` in `create`, `add` and `adopt`, also after a member, where `ORM624` would show a rule that is refused too. `remove` takes the members and a `name:` alone, as before.

## The editors

- **FR-020**: Completion offers `across_tenants:` with `true` in `unique` and `postgres::no_overlap`, and the hover of both has it. The
  grammars take any `name: value` there and do not change; a test of that of GoodbQL says so. That of `.goml` has no form to test, as no
  migration has the word.

## Diagnostics

`ORM706`, an error: `across_tenants: true` where it silences nothing.
