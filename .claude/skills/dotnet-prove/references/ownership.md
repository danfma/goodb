# Ownership and borrowing

## Transfers and fields

For ownership across branches, test a second alias and a move on just
one path. A mutable loan allows writes and reborrowing during the call.
For borrowed results, test each possible source and a child read after
the parent moves.

For [owned fields and returned loans](https://onurgumus.github.io/DotNetProve/topics/ownership-transfers.html#move-a-buffer-into-a-field),
mark the caller too. A field annotation alone selects no methods. Test a
saved alias after an `[Owned]` store, replacement on one path and a cycle.
Use `[return: BorrowedMutFrom(nameof(box))]` with a `[BorrowedMut]` input
for an exclusive view. Check a read after the parent is accessed again.
For a [partial move](https://onurgumus.github.io/DotNetProve/topics/ownership-transfers.html#move-one-field-out)
use a direct `Interlocked.Exchange(ref pair.Left, null)` on an independent
`[Owned]` field of an owned parent. Check a second take, an old alias and
whole-object use after a conditional refill. Test independent sibling
writes with distinct constructor inputs and a counterexample with shared
children. If independence is unknown, leave extraction unresolved.

## Arrays and slices

For [array loans](https://onurgumus.github.io/DotNetProve/topics/ownership-transfers.html#borrow-array-elements-and-slices),
check adjacent and overlapping primitive array slices with `AsSpan(start, count)`.
Test a saved element after a whole-array move. Unknown offsets can overlap.
Reference array stores move an owner. Reads borrow it shared because slots
can alias. Check bounds and nulls separately.

For a [returned array slice](https://onurgumus.github.io/DotNetProve/topics/ownership-transfers.html#return-a-span-tied-to-an-array),
pair `Span<T>` with `[BorrowedMutFrom]` and a `[BorrowedMut]` array.
Use `[BorrowedFrom]` for `ReadOnlySpan<T>`. Name every possible source.
Test overlapping writes and a move after the call. A helper that does
more than slice can affect the entire array.

For [span arguments](https://onurgumus.github.io/DotNetProve/how-to/borrow-spans.html),
pass a by-value `[BorrowedMut] Span<T>` or `[Borrowed] ReadOnlySpan<T>` of
primitive elements. Tie a returned `Slice` to the named span parameter.
Test a nonzero parent offset, overlapping arguments and parent reuse
before and after the last child access. Unknown offsets may overlap.

With scoped span inference, select the checked caller. An unmarked static
helper can take primitive scalars and by-value `scoped Span<T>` or
`scoped ReadOnlySpan<T>` of primitive elements and return a scalar or void.
For F#, use `[<ScopedRef>]` and keep the call visible with `NoInlining`.
Test a shared read, a write through a shared input and overlapping arguments.
The checker follows the body and propagates mutable loans through calls.
A scoped parameter alone selects no check. Keep explicit borrow contracts
for returned views and for independently checked methods.

## Pools, streams and exception handlers

For [pooled arrays](https://onurgumus.github.io/DotNetProve/topics/ownership-transfers.html#rent-an-array-and-give-it-back),
use `ArrayPool<T>.Shared` with a primitive element type. Test a read and a
second `Return` after the first, including in `finally`. The check follows
`finally` and `catch` after an interrupted `try`, so test a move that is
followed by a call that can throw. Reading a framework object after
`Dispose` fails.

A proof that says `does not check that every pooled array or disposable
object is released` leaves leaks open. Report that limit with the result.
Passing a tracked array to a framework method such as `Stream.Read` is
skipped, as are exception filters. A possible null needs a guard before
an ownership transfer. For pooled arrays, check null safety separately.
A normal return from `Return` invalidates aliases. Replacing a rental from
the same call site in a loop may leave the check unresolved.

## Zero temporary scopes

For one synchronous round, start with `using var scope = Temporary.Open();`
in C# or `temporary { ... }` in F#. A lexical `using` or `use` never
copies a returned reference. The F# builder copies out a returned string.
Use an explicit arena for storage the caller controls.

Run the native Zero SDK build to check the scope. ZERO035 reports a
possible escape or late use. ZERO036 leaves the lifetime unverified.
For a separate [NoEscape proof](https://onurgumus.github.io/DotNetProve/topics/arena-lifetimes.html#temporary-scopes-in-zerocsharp),
use a prover build with temporary scope support. Mark the method with
`[NoEscape]` or `[<NoEscape>]`. Pass the matching Zero core via `--corelib`
and BflatLib via `--ref`. Include the Zero FSharp.Core and FSharp.Control
implementations for F#. The C# `Temporary.Run` callback form is outside
this proof model.

The same method can close other objects with `using` or `use`: their
`Dispose` is followed on every way out if the object's exact class is known.
A `finally` written by hand is skipped, so prefer `using`.

For [directly awaited Zero request helpers](https://onurgumus.github.io/DotNetProve/topics/arena-lifetimes.html#directly-awaited-zero-request-helpers),
mark the static `Task<int>` handler or helper with `NoEscape`. Use the checked
native implementation of BflatLib with request tracking. Check both compiler
modes, a dropped task and a static store after suspension. The caller must
join the returned task in the same request. The proof assumes SDK-checked
callers and runtime cleanup. Test faults and cancellation separately.

Inspect every verdict at `--widths 32,64`. Test both F# optimization modes.
A proved F# callback can still allocate its closure before the scope opens.
For native SDK code use `use scope = Temporary.Open()` when optimization
is off. The SDK rejects retained builder callbacks with ZERO036.
Pair a primitive array read with a read after disposal. With `CheckOwnership`,
pair a fresh array handoff with a use after the move. For conditional
returns, try a static store on one branch. The SDK and prover accept
different control flow. A skipped check remains unresolved. These proofs
cover normal execution only.

## Lists and collections

For [list ownership](https://onurgumus.github.io/DotNetProve/how-to/borrow-lists.html),
test a saved `CollectionsMarshal.AsSpan` view across `List<T>.Add` or
F# `ResizeArray<T>.Add`, including through a `[BorrowedMut]` helper.
Reacquire the view after structural edits. Test a stale enumerator and
a separate numeric copy. Reference element stores move mutable objects
and reads borrow them shared. Check bounds and exceptions separately.

For [Zero collection ownership](https://onurgumus.github.io/DotNetProve/reference/collections.html#zero-collection-ownership),
supply the matching Zero core and BflatLib. For array slices, use the
optimized forwarding overloads and check an overlapping range as well
as adjacent slices. Test an `ArenaList<T>` span
after editing a copied handle, then reacquire it. Use `[BorrowedMut]` for
writable inputs. Check growth through an outer `ArenaList<T>` copy inside
an object scope. Only a known scope-local handle can safely pass the
`Add` check there. Pair a scope-local queue with an outer queue that
tries to retain a scoped item. Check arena resets separately.

For [dictionary ownership](https://onurgumus.github.io/DotNetProve/how-to/borrow-dictionary-values.html),
justify `[DefaultComparer]` on inputs. Test a saved reference from the
indexer or `TryGetValue` after replacement and removal, including through
aliases. Treat `Remove(key, out value)` as shared access to the object.
Test both branches of a direct `TryAdd`. Success moves a mutable value,
failure leaves the owner live. Check key existence separately.

For [HashSet ownership](https://onurgumus.github.io/DotNetProve/how-to/borrow-sets.html),
justify `[DefaultComparer]` and check for user-defined equality. Test both
branches of a direct `Add` or `Remove` with a saved enumerator. Success ends
the borrow. A mutable item moves on insertion. A copy, `UnionWith` or
`SymmetricExceptWith` can retain mutable references, consuming the source
set. Require a known exact source for set operations.

For [queue and stack ownership](https://onurgumus.github.io/DotNetProve/how-to/own-queue-items.html),
pair `[OwnedElements]` with `[Owned]` or `[BorrowedMut]` only when entries
own disjoint mutable graphs. Check duplicate insertion, use of an earlier
peek after removal, and both branches of a direct `TryDequeue` or `TryPop`.
An unknown input may hold the same object twice. Check empty cases separately.

For [F# collections](https://onurgumus.github.io/DotNetProve/how-to/borrow-fsharp-collections.html),
treat list heads and map values as shared. Test each possible source of
a two-list queue and a newly added map value. Pair the correct
`BorrowedFrom` declaration with one that omits a source.

## Iteration and lifetimes

For [iteration lifetimes](https://onurgumus.github.io/DotNetProve/how-to/iteration-borrows.html),
test a fresh borrow on each pass and a saved alias after the back edge
or loop exit. Check a span enumerator's `Current` reference after `MoveNext`
and compare with a scalar copied beforehand. The experimental rule
conservatively confines new borrows to the compiled iteration. Check
bounds, termination and iterator protocol separately.

Use `MethodImplOptions.NoInlining` on F# ownership signatures, including
those in referenced F# libraries. Keep those libraries beside the specs
or pass them with `--ref`. A borrowed result needs a tracked source. If a
check reports `a borrowed result requires a tracked source`, mark the
factory `[return: Owned]` only if it really transfers ownership.
For a view, declare its actual source instead. Combine
with `[NoEscape]` for arena disposal. Verify each named verdict with
the matching annotations and a prover supporting the selected scope API.
