# Loops and data structures

## Bounds and induction

For loops and recursion, distinguish an explicit input bound from induction.
For C# `Prove.UpTo`, supply a nonnegative constant. A bound of zero still
checks empty inputs. Report the bound with the result.
For [backward merge and sorted array compaction](https://onurgumus.github.io/DotNetProve/topics/loops.html#merging-and-compacting-sorted-arrays),
try optimized C# without loop markers. State prefix order in the spec with
`Contract.ForAll`. Check merge multiplicities using an arbitrary cutoff.
For compaction, compare membership of an arbitrary value before and
after the call and check strict output order. A failed inferred invariant
alone leaves the claim unresolved.

For an unbounded claim, look for an invariant preserved by each step and a
decreasing measure. For scalar field updates in a loop, try proving
untouched fields unchanged with just the counter invariant. Check whether
an earlier iteration can enable a write, including through an alias.
Specify facts about fields that can change in the invariant.
See the [proof patterns](https://onurgumus.github.io/DotNetProve/concepts/proofs.html).

## Linked lists

For [mutable linked nodes](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#linked-node-identity-and-order),
use `Prove.Assume(Prove.Acyclic(head, nameof(Node.Next)))` only for a justified
acyclic domain. Include null. Save `var before = Prove.Nodes(head);` before
calling the actual method. For reversal return
`Prove.SameNodes(result, before.Reverse())`. This checks identities even with
duplicate values. You can also save `var expected = Prove.Nodes(head).Reverse();`
before the call. Supported projections can use locals on either side of
the call. Always capture the input identities first. Test a two-node
chain whose original head becomes the tail. The node markers throw at
runtime. Treat a failed induction as unresolved and check any reported
short chain by reference identity.

For [reordered segments](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#reordering-chain-segments),
compose `Take`, `Skip`, `TakeLast`, `SkipLast`, `Reverse` and `Concat` on the
saved snapshot. Use nonnegative constant counts. Moving the last node to
the front gives `before.TakeLast(1).Concat(before.SkipLast(1))`. Check
two nodes for lost links and three for the direction of rotation. A direct
recursive call needs a strict suffix and a full permutation spec.

For [read-only node selection](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#selecting-a-node-by-position),
compare the returned reference with `nodes.ElementAtOrDefault(nodes.Count() / 2)`
for the later middle or use `(nodes.Count() - 1) / 2` for the earlier one.
Use a saved `Prove.Nodes` snapshot. Check null, a singleton and two distinct
nodes with equal values. Snapshot counts are mathematical lengths. Keep
claims about executable LINQ overflow separate.

For [linked-list cycle detection](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#detecting-cycles-in-linked-lists),
use `bool expected = !Prove.Acyclic(head, nameof(Node.Next));` and compare
the method result with `expected`. Keep cyclic inputs in scope by omitting
any acyclicity assumption. Check null, a self-loop, a prefix leading to a
cycle and a chain of distinct nodes with equal payloads. A repeated concrete
state can show nontermination. A failed induction leaves the claim open.

For [two chains with possible sharing](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#shared-tails-in-linked-lists),
assume acyclicity separately for each input on the same link. Keep identical
heads, disjoint lists and shared suffixes in the domain. For read-only queries
use `Prove.Nodes` with LINQ set operations and `ReferenceEqualityComparer.Instance`,
then `FirstOrDefault` or `LastOrDefault`. Compare references. A repeated state
can witness nontermination. A failed induction alone leaves the result open.

For [merging sorted chains](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#merging-sorted-linked-lists),
assume acyclicity on each input, `Prove.Disjoint(a, b)` only if justified,
then `Prove.Sorted` on each using the same signed integer field. Save
`Prove.Nodes(a).Concat(Prove.Nodes(b))` before the call. Check both
`Prove.Sorted` and `Prove.SameNodeSet` on the result. Include equal keys
and empty inputs. If sharing is allowed, check a shared singleton before
claiming the method terminates with a valid chain. For [direct recursion](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#recursive-calls-on-disjoint-chains),
use the same spec. Check that each call receives disjoint chains of smaller
total length. For [multiple calls](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#ownership-across-recursive-calls),
track the original nodes behind each result. Reusing an old head or
accessing links inside a result can leave the proof open. Report the
assumption of sufficient stack space.

For [linked-list sorting](https://onurgumus.github.io/DotNetProve/topics/linked-lists.html#sorting-a-linked-list),
assume acyclicity and keep unsorted inputs in scope. Save `Prove.Nodes`
before the call and check `Prove.Sorted` and `Prove.SameNodeSet` on its
result. Include duplicate keys and a descending pair. For insertion sort,
check a reversed comparison on `[1, 0]` and a lost prefix on `[0, 1]`.
The spec allows either order for ties. For merge sort, check the helper
as part of the caller proof. A part passed directly to the helper must
be provably a singleton. A failed helper induction alone leaves the
caller unresolved. Report stack and allocation assumptions.

## Trees

For [binary tree transformations](https://onurgumus.github.io/DotNetProve/topics/binary-trees.html#binary-tree-identity-and-mirroring),
use `Prove.IsTree` only when cycles and shared children are excluded.
Snapshot with `Prove.TreeNodes` before mutation. Use `Prove.Mirrored` to
check inversion at every node or `Prove.SameTree` for preservation. Include
a tree of depth three to expose a swap that only changes the root.

For [child permutations](https://onurgumus.github.io/DotNetProve/topics/binary-trees.html#rearranging-children-at-every-node),
name two to eight distinct child fields in `Prove.IsTree`. Snapshot
`Prove.TreeNodes` and pass the original source field for each output
slot to `Prove.PermutedChildren`. Test a sparse tree with a grandchild
to detect repeated visits through aliases. Report the assumption of
sufficient call stack.

For [array or list children](https://onurgumus.github.io/DotNetProve/topics/binary-trees.html#trees-with-array-or-list-children),
use `Prove.IsTree(root, nameof(Node.Children))` only when every node has
a non-null collection and non-null children have unique paths. Snapshot
`Prove.TreeNodes` before the call and check `Mirrored` or `SameTree`.
Include null slots, a child with two distinct leaves and an empty root.
Report the stack assumption and any unresolved traversal step.

For [indexed child edits](https://onurgumus.github.io/DotNetProve/topics/binary-trees.html#editing-child-collections),
use `ChildInserted`, `ChildRemoved`, `ChildReplaced` or
`ChildRemovedAtEveryNode` with a `TreeNodes` snapshot. For insertion or
replacement, check that `IsTree` on both inputs and `DisjointTrees` are
justified, including separate mutable lists. Keep invalid positions in
scope unless the caller guarantees a valid slot. Include insertion at
the end and a missing slot at the parent that exists in a descendant.
For `NoOverflow`, check slot zero with any unsigned index arithmetic.
Restoring the final index can hide an intermediate wrap.
Report the assumptions of successful growth and sufficient stack.

For [subtree moves](https://onurgumus.github.io/DotNetProve/topics/binary-trees.html#moving-a-subtree),
use `IsForest`, snapshot both parents with `ForestNodes` and check
`ChildMoved`. Confirm that every node owns its list. Test reordering
within one parent using the index after removal, and a move under a
grandchild that must leave both lists unchanged. Only assume
`DisjointTrees` or `CanMoveChild` when guaranteed by callers. Report
unresolved search induction, stack and growth assumptions.

For [binary search tree validation](https://onurgumus.github.io/DotNetProve/topics/binary-trees.html#strict-in-order-tree-keys),
assume only `Prove.IsTree`. Compare the validation result with
`Prove.StrictlyIncreasingInOrder(root, nameof(Node.Key))`. Include invalid
trees, a duplicate, a grandchild that violates an ancestor bound and
both integer extremes. The recursive check assumes sufficient stack.
A failed induction about the helper leaves the claim open.

For [binary search tree deletion](https://onurgumus.github.io/DotNetProve/topics/binary-trees.html#removing-a-key-from-a-binary-search-tree),
assume a tree with strictly increasing in-order keys. Snapshot `Prove.TreeKeys`
before mutation and call `Remove(key)` on that snapshot. Check both strict
ordering and set equality on the returned tree. Include absent keys and
roots with two children. A set alone hides duplicate replacements. When
both children change, check that their results stay separate. Report the
assumption of sufficient call stack.

## Tries and grids

For [array-backed C# tries](https://onurgumus.github.io/DotNetProve/topics/prefix-sets-and-grids.html#prefix-sets),
use `Prove.PrefixSet<T>` alone in a parameterless static void spec. Name
insertion, exact search and prefix search in that order. State the inclusive
alphabet and maximum length. This checks nonempty keys over sequential
histories from a fresh instance. Test a proper prefix before insertion
and check that inserting it preserves a longer word. Inspect the history
verdict separately from constructor initialization. The marker throws at runtime.

For [connected components](https://onurgumus.github.io/DotNetProve/topics/prefix-sets-and-grids.html#counting-connected-components),
start a single-input C# spec with `Prove.Assume(Prove.BinaryGrid(grid, maxRows, maxColumns))`.
Use justified dimension limits and compare the optimized traversal with
`Prove.Components4(grid, '1')` or `'0'` as appropriate. Query the expected
count before the traversal. Check diagonal contact and duplicate visits.
For flat visited storage use `new bool[rows * cols]` with the same
`row * cols + column` indexing for every read and write.
Grid markers throw at runtime. A skipped traversal or failed induction
leaves the count unresolved.
