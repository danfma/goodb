# Records, collections and F# patterns

## Record arrays

For arrays of records with [nullable checking](https://onurgumus.github.io/DotNetProve/reference/types-and-nullability.html#nullable-annotations)
enabled, use `Line[]` for inputs with every slot filled. Use `Line?[]` in C#
or `(Line | null)[]` in F# when missing lines are allowed. Check callers and
writes through aliases. A new reference array starts with null slots.
For [record arrays held in fields](https://onurgumus.github.io/DotNetProve/reference/arrays-and-spans.html#records-in-array-slots),
check for null elements on input objects even when the field declares `Line[]`.
Two fields can share an array with each other or with a parameter.

## F# active patterns and Choice

For [F# active patterns and Choice](https://onurgumus.github.io/DotNetProve/reference/fsharp.html#f-active-patterns-and-choice),
match the actual pattern and check each branch against the original input.
Include a boundary that distinguishes adjacent cases. Check the payload
as well as the case. For nested `Choice` values, follow the selected case
at each level. Use `=` for contents and `obj.ReferenceEquals` for identity.
For a `[<ReferenceEquality>]` record, even `=` needs object identity.
The array model retains only the record's fields and nullness, so a
choice comparison that needs that identity remains unresolved.
Check whether two choices share a mutable record payload, even when the
choices themselves are distinct. For `StateMachine`, use a pure initializer
for a choice state and observe an outer command case such as `"Choice1Of2"`.
Check acceptance separately. Workflow record payloads inside choices must
be immutable. Replay the selected payload at each level, reusing nested
choices with matching identity labels even when their outer commands are
distinct. A skipped pattern body or unsupported custom equality leaves the
claim unresolved.

## Records and aliases

For [F# records with option or Result fields](https://onurgumus.github.io/DotNetProve/how-to/check-managers.html),
match every case. Compare stable IDs when distinct objects can represent
the same person. Keep rejection cases in the proof domain. A check of a
direct relationship leaves longer cycles open.

Use `obj.ReferenceEquals(before.Next, after.Current)` to check that a
transition transfers the same F# `option` object. Two `None` values match.
Wrapping the same payload in a new `Some` changes identity. To check the
identity of the payload alone, pattern match first and compare the contents
with `obj.ReferenceEquals`.

For [immutable records across calls](https://onurgumus.github.io/DotNetProve/reference/objects.html#preserving-immutable-data-across-calls),
check the original and updated values separately. Include a case with a
shared mutable child when testing preservation. For a
[list of F# records](https://onurgumus.github.io/DotNetProve/reference/fsharp-lists.html),
check the length and compare the relevant fields at an arbitrary valid
index. Handle the empty list separately. Use `obj.ReferenceEquals` for
identity. Two positions can refer to the same record. Check non-null
elements at every position when passing a list to a contracted helper
or storing it in a field. A fresh list element can share a caller's child.
A skipped result leaves that identity question open. Whole-list structural
equality of records remains unsupported.

For [mutable records in lists](https://onurgumus.github.io/DotNetProve/reference/fsharp-lists.html#mutable-records-in-lists),
check a write at one index and a read at another. Distinct indices can
hold the same object, even across two lists. Include a direct argument
that aliases an element. For a contracted helper, check an untouched
field and test a caller that would fail if it missed the write.

For [F# list callbacks](https://onurgumus.github.io/DotNetProve/reference/fsharp-lists.html#references-in-list-callbacks),
test repeated references and distinct inputs. Check filter membership
before changing the field that determined it. Check writes to captured
state in callback order. The ordered model handles known lengths up to
64. For arbitrary lengths, a map can forward its argument or a captured
sealed object. Report the scope of the proof.

For [record filters](https://onurgumus.github.io/DotNetProve/reference/fsharp-lists.html#filtering-lists-of-records)
on arbitrary-length F# list parameters or record fields, use non-null
elements and simple field tests. Compare the saved result with a second
filter after a write through an alias. For a mutable list field, save the
original list with `let` and check both branches of a conditional replacement.
Replay counterexamples that depend on how many unread
elements passed the predicate.

For [`List.forall` and `List.exists` on records](https://onurgumus.github.io/DotNetProve/reference/fsharp-lists.html#checking-record-list-predicates),
use simple field tests over non-null elements. Include the empty list and
a decisive element at an arbitrary valid index. If an alias can write,
compare the saved Boolean with a fresh scan. A field value marked
`at scan` describes what the predicate saw at that point in the method.

For [F# record searches](https://onurgumus.github.io/DotNetProve/reference/fsharp-lists.html#finding-the-first-record),
test two distinct matches and check the first with `obj.ReferenceEquals`.
Include a repeated reference and search again after a write. Check the
`None` path for `List.tryFind`. For `List.find`, prove a match still exists
at the call, especially if an alias can write after an earlier guard.
If a miss is intended, check the `KeyNotFoundException` path.

For an F# `let` binding or a read-only view, check whether an alias can still change the data. A string
has stable UTF-16 contents. A read-only span over a character array can
observe writes to that array. An invalid array index through
`IReadOnlyList<T>` throws `ArgumentOutOfRangeException`. Direct indexing
throws `IndexOutOfRangeException`. When testing a selected reference, include
the case where both choices name the same object. For a captured F#
`let mutable`, check what the closure sees after reassignment.

For [inferred field writes](https://onurgumus.github.io/DotNetProve/reference/objects.html#inferring-field-writes-across-calls),
test callers with distinct and shared arguments. For a nested write like
`holder.Account.Balance`, check whether two holders share the same account
or another argument names it. Distinct holders can share mutable state.
Check both sides of a conditional write. Save the guard before the call if the helper can change
it. Check that the field stays unchanged on the path that skips the write.
Use a postcondition when the caller needs the new value after a write.

## Copies and borrowed results

Use the [ownership guide](https://onurgumus.github.io/DotNetProve/how-to/check-ownership.html)
to check a copy in C# or F#. Save the original field value before editing
the copy. A saved reference can observe the same edit.

For [fresh and borrowed results](https://onurgumus.github.io/DotNetProve/reference/objects.html#fresh-and-borrowed-results),
call a factory twice and check whether changing one result affects the
other or the input. For a borrowed result, check the original after
writing through the alias. A stable F# `let` alone says nothing about
exclusive access. Check both paths if the helper can return either kind.
For a nested copy, compare child identities and write through one child.
An F# record update can copy a mutable child reference unchanged. Test
whether two fields of the result can share the same new child too.
If a factory replaces a child, save the old reference and check writes
through both references. Include the path that skips the replacement
and a case where the receiver might belong to the caller.
If a helper stores its result in a caller's field, compare identities
and check that a write through the result is visible through the field.
Keep the old child too and check whether it still shares that write.
For a [conditional assignment](https://onurgumus.github.io/DotNetProve/reference/objects.html#when-a-helper-can-skip-the-assignment),
check that the field keeps its original reference when the helper skips
the store. Include a case where both references already name one object.
For [successive assignments](https://onurgumus.github.io/DotNetProve/reference/objects.html#reading-between-reference-assignments),
check the reference saved between writes as well as the final fields.
Pass the same receiver twice to test whether the second write overwrites
the first through another argument.
For [reference and scalar writes](https://onurgumus.github.io/DotNetProve/reference/objects.html#combining-reference-and-scalar-writes),
check which child each write reaches before and after replacement.
Test both shared and distinct children. Use a postcondition for the
new scalar value when the caller needs it.

## Lists and transformations

For [exact F# filters](https://onurgumus.github.io/DotNetProve/topics/list-pipelines.html#checking-an-exact-filter),
use `Prove.IsFilterOf(source, result, predicate)` from the matching
`annotations/Prove.fs`. State the expected rule independently with a
pure predicate. Check a missing match, a duplicate and a changed cutoff.
For [filter monotonicity](https://onurgumus.github.io/DotNetProve/topics/list-pipelines.html#raising-a-filter-cutoff),
use `Prove.IsSubsequenceOf(earlier, later)` to allow new matches while
preserving order and duplicates. Include equal cutoffs and test a strict
boundary. Check exact eligibility separately. Use the same input list and
predicates that give equal answers for equal values. Separate lists or
string identity tests need a proven length of at most eight on each side.

For [F# lists of records with decimal totals](https://onurgumus.github.io/DotNetProve/topics/list-pipelines.html#filtering-records-by-a-total),
check overflow before the cutoff and test inclusion at the boundary separately.
A filter returning no rows passes `List.forall`. If the application guarantees
a safe range for each amount, use a named predicate with `List.forall`.
Check the total independently on a single record. For optimized `List.sumBy`
or zero-seeded additive `List.fold`, try nonnegativity and an upper bound
of length times the per-item maximum. These checks can cover every list
length. When prepending a nonnegative item, leave room below `Int32.MaxValue`
and check that the total cannot decrease. Decimal addition can round.
A proven inner length of at most eight also allows exact evaluation.
Use only bounds justified by the application. An inconclusive fold leaves
the claim open.

For [F# list transformations](https://onurgumus.github.io/DotNetProve/topics/list-pipelines.html#comparing-a-list-before-and-after-a-map),
use a read-only `List.map` and compare the original and updated lists with
`List.forall2` in an optimized build. Check preserved fields and the intended
change separately. A nondecreasing total can hide a missing update.
Mapping evaluates every element. A pair predicate can return false before
it reaches a length mismatch. Check a faulty update and any overflow.

For [F# callback purity](https://onurgumus.github.io/DotNetProve/topics/side-effects.html#automatic-purity-inference-for-f-callbacks),
leave ordinary helpers unannotated, including in Release. To inspect a
call that was inlined, try a separate build with `-p:Optimize=false`.
Check a read and a write through the same capture. Use `[<Pure>]` or `--fsharp-purity`
for an independent method guarantee. Check exceptions and overflow
separately. An unresolved callback leaves the collection claim open.

For [higher-order F# folds](https://onurgumus.github.io/DotNetProve/topics/list-pipelines.html#higher-order-folds-in-f),
pass a concrete callback to the real helper. Check both branches when
selecting a closure and test different captured values. Include the empty
seed and an order-sensitive example for `List.foldBack` or `Array.foldBack`.
For arbitrary lengths, keep callbacks read-only and track changing values
in the accumulator. A successful short example alone gives no induction proof.

For [F# list pipelines](https://onurgumus.github.io/DotNetProve/topics/list-pipelines.html#checking-a-list-pipeline),
test the real composition and capture different first arguments. Check an
exact single-element result as well as bounds on the aggregate. A map
visits every retained item. Check the first decisive element for `List.exists`,
`List.forall` and `List.tryFind`, including an empty list, a miss and a
later element that would throw if reached.

For [F# computation expressions](https://onurgumus.github.io/DotNetProve/how-to/check-computation-expressions.html),
use the real builder. Check the result on both success and failure. A
`Contract.Assert` after `let!` applies only when the builder runs that
continuation. A failure in a generated `Invoke` can point to this assertion.
Supply a concrete callback whose compiled body is available.

## Dictionaries and sets

For [C# dictionaries](https://onurgumus.github.io/DotNetProve/reference/collections.html#dictionaries-maps-and-sets),
use `[DefaultComparer]` on inputs only when justified. Check the old value
as well as the count when distinguishing replacement from a rejected
`TryAdd`. Count bounds apply on successful return. A symbolic count
alone does not show that a dictionary of that size can be allocated.
For [loops over numeric dictionaries](https://onurgumus.github.io/DotNetProve/topics/loops.html#dictionary-lookups-in-a-loop),
try the ordinary optimized C# loop first. A forward `int[]` scan that
stores `seen[nums[j]] = j` in an empty `Dictionary<int, int>` can infer
loop facts, including when a lookup returns early on a match. Keep
input assumptions and the required result in the spec. For loops
needing explicit facts, use `ContainsKey`, guarded
indexer reads and `Count` in invariants. Use `Contract.ForAll` over array
positions to relate a key to its stored index. Check that the lookup
cannot reuse the current position when distinct indices are required.
Treat `inferred dictionary state inconclusive` as unresolved. The inferred
count bounds can admit unreachable states. Try a small concrete array to
check a suspected failure.

For [C# HashSet algebra](https://onurgumus.github.io/DotNetProve/reference/collections.html#hashset-algebra),
use `[DefaultComparer]` only when justified. For an input passed as the
source of a set operation or copy, establish the exact runtime type
to exclude custom enumeration. Record membership at an arbitrary key
before mutation. Include shared references, empty inputs and overlap.
Use `SetEquals` for contents and `==` for identity. A subset check alone
allows losing every member. Reproduce a failure with local sets when
the reported counts alone do not identify the keys.

For [F# set algebra](https://onurgumus.github.io/DotNetProve/reference/collections.html#f-set-algebra),
use stable keys. Check `Set.isSubset after before` to rule out new members.
For an exact rule, compare `Set.contains` at an arbitrary key with an
independent condition. Equal counts can hide a replacement. Include
overlap and empty inputs. Algebra supports up to ten input sets per key
type. Replay a concrete failure with sets built from literals when a
reported input count leaves the keys unknown.

## Text, dates and IDs

These calls have [exact rules](https://onurgumus.github.io/DotNetProve/reference/text-and-numbers.html#strings),
so a proof that uses them stays unconditional:

- `IsNullOrWhiteSpace`, `char.IsWhiteSpace` and `char.IsDigit`. `IsDigit` accepts
  digits of every script. Write `c >= '0' && c <= '9'` when only ASCII is meant.
- `Trim`, `TrimStart` and `TrimEnd` without an argument or with one `char`.
- `StartsWith` and `EndsWith` with a `char` or with `StringComparison.Ordinal`,
  and `Contains` with a `char` or a literal. Without `Ordinal`, the string
  overloads of `StartsWith` and `EndsWith` depend on the culture and are skipped.
  Ask the user before changing production code to `Ordinal`, because results can
  differ.
- `CompareOrdinal` and F#'s string `compare`, `<` and `>`. Test only the sign.
- `Guid` equality, and `DateTime` and `TimeSpan`
  [arithmetic](https://onurgumus.github.io/DotNetProve/reference/fsharp.html#calculating-with-time-values).
  `makes a date out of range` is a real failure: .NET throws there. Limit the
  date in the spec when the caller guarantees it.

A `StateMachine` skips `IsNullOrWhiteSpace` on a command's text. Put the test in an
opaque helper with `NoInlining` when the rule doesn't depend on what is blank, and
report the condition.

`DateTime.UtcNow` and `Guid.NewGuid()` are skipped. Pass the time or ID in as an
argument, so that the proof covers every value.

## F# song selection

Keep [time values](https://onurgumus.github.io/DotNetProve/reference/fsharp.html#comparing-time-values)
in records and options for comparisons. Compare `DateTimeOffset` by UTC
instant, `DateTime` by ticks and `TimeSpan` by signed duration. Check equality
at the last airtime. For `Map<string,string>` check replacement and a
distinct key, and guard indexer reads. Use partial active patterns directly,
including Boolean and parameterised forms. On a skip, follow the field path
and check the operations in each pattern.
