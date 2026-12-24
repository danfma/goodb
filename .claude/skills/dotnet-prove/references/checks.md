# Choose a check

| Question | Check |
| --- | --- |
| Does a business rule always hold? | Put a single operation's guarantee in `Contract.Ensures`. For a separate policy check, call the real operation from a Boolean spec and use `Prove.Assume` only for justified scenario constraints. |
| Does a workflow rule hold for every finite command history? | Use [StateMachine](https://onurgumus.github.io/DotNetProve/topics/state-machines.html) on a Boolean spec of the state, a transition, or a state and one observed-command flag. Use the actual transition function and a justified initial state. Use a fieldless case, an enum member or a pure initializer such as `nameof initial`. Give the initializer a distinct name from every state case and enum member. For [data-carrying states and guards](https://onurgumus.github.io/DotNetProve/topics/state-machines.html#guards-and-data-carrying-states), write an explicit spec. F# unions and closed C# record hierarchies can carry multiple fields on states and commands. Check both acceptance and rejection at a `when` boundary. Choose `nameof Command.Approve` for any approval or `"Approve(Manager)"` for one role. Preserve any payloads that affect decisions. |
| Does every input match exactly one rule? | Use a [decision table](https://onurgumus.github.io/DotNetProve/topics/decision-tables.html) with `[DecisionTable]` or `[<DecisionTable>]` and a named `Prove.Rule` per predicate. Return a Boolean comparing the actual decision with the intended outcome to check policy correctness too. |
| Can an async worker lose an update across an await? | Use [Prove.ConcurrentAsync](https://onurgumus.github.io/DotNetProve/how-to/concurrency.html#async-workers) once in a synchronous `[ConcurrentProve]` Boolean spec. Pass two to four task-returning delegates. Check the returned values and shared state after the join. |
| Can concurrent calls race, lose an update or deadlock? | Use experimental [ConcurrentProve](https://onurgumus.github.io/DotNetProve/how-to/concurrency.html) on a static Boolean spec. Use [symbolic inputs](https://onurgumus.github.io/DotNetProve/how-to/concurrency.html#symbolic-inputs) of type `int` or `bool` and leading `Prove.Assume` calls for the intended domain. Set up the shared object, call `Prove.Concurrent` once with [two to four delegates](https://onurgumus.github.io/DotNetProve/how-to/concurrency.html#three-and-four-workers), and check the results and final fields. |
| Does an implementation accept every permitted input and keep the interface guarantee? | Use a [contract class](https://onurgumus.github.io/DotNetProve/topics/type-contracts.html#interface-contracts) and check each implementation assembly. Keep base and derived invariants together. Open dispatch still needs a known receiver. |
| Which exceptions may escape? | Use [Throws](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#allowing-specific-exceptions) once per permitted exact type. Normal returns are allowed. Check that a helper used by contract has a matching or narrower list or `NoThrow`. |
| Does every invalid input throw the expected exception? | Use [MustThrow](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#requiring-an-exception) on a separate spec calling the validator. Restrict inputs to the invalid domain and check the exact exception type. A normal return, FailFast or a different exception fails the claim. |
| Can a method throw on valid inputs? | Use [NoThrow](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#checking-for-exceptions). Check the domain including entry guards. A helper used through its contract needs its own promise. A missing promise alone gives no throwing input. |
| Can intermediate integer arithmetic wrap? | Use [NoOverflow](https://onurgumus.github.io/DotNetProve/topics/integer-overflow.html) or a checked operation. Catching or allowing an overflow still violates `NoOverflow`. A final result in range can hide earlier overflow. |
| Does an optimization preserve results? | Use [EquivalentTo](https://onurgumus.github.io/DotNetProve/topics/compare-implementations.html) with an independent reference, or compare both in a boolean spec. Keep the original domain. |
| Would a spec catch a wrong boundary or operation? | Run [mutation analysis](https://onurgumus.github.io/DotNetProve/topics/spec-strength.html#checking-spec-strength-with-mutations) with `mutate_project` or `dotnet prove Rules.dll --mutate --only eligible --report json`. Select the implementation. |
| Which guarantees do callers rely on? | Call `mutate_contracts` or run `dotnet prove Rules.dll --mutate-contracts --only Discount --report json`. Select the callee and build with `CONTRACTS_FULL`. |
| Can mutable state affect the result for equal argument values? | Use [Deterministic](https://onurgumus.github.io/DotNetProve/topics/side-effects.html#checking-determinism). It includes purity and compares supported immutable F# records, options, strings and maps by value. Avoid reference identity tests. If the comparison is skipped, inspect `contractStatus` and the caller's assumptions. A proved contract leaves determinism unresolved. |
| Can the method write existing state or allocate? | `Pure` checks writes. `NoAlloc` checks allocations. A fresh array can pass the first and fail the second. |
| Can a caller use a moved buffer or a stale view? | Check [ownership transfers](https://onurgumus.github.io/DotNetProve/topics/ownership-transfers.html) with `[Owned]`, `[Borrowed]`, `[BorrowedMut]`, `[return: Owned]` and `[return: BorrowedFrom(nameof(data))]` in a matching experimental build. |
| Can a reference outlive a Zero temporary scope or explicit arena? | See the experimental [NoEscape check](https://onurgumus.github.io/DotNetProve/topics/arena-lifetimes.html). |

## Discover contracts

For unannotated C# or F# methods, use `dotnet prove Specs.dll --suggest` with a build that supports [discovery](https://onurgumus.github.io/DotNetProve/topics/discover-contracts.html#discovering-contracts). Review proposed safety conditions with the API owner and check external callers. A proved implementation property may be stronger than the intended API. Rebuild and check accepted annotations without discovery. No suggestions is an inconclusive outcome.

Discovery respects nullability metadata and skips standalone null checks by default. Use `--suggest --suggest-null-checks` when reviewing nullable or unannotated parameters. Keep any null guard needed to evaluate a bound safely.

Read the [evidence labels](https://onurgumus.github.io/DotNetProve/topics/discover-contracts.html#reading-a-discovery-result) before proposing edits. **Suggested** can include preconditions projected from a helper, collection bounds or result guarantees. It can exclude valid inputs or overstate a result. Keep a verified range condition and any postcondition that depends on it together. Use `CONTRACTS_FULL` to retain callee contracts. **Required for proof** points to something to review. **Refuted** identifies a failing execution or caller. **Incomplete** leaves open questions after the per-method budget (default 1000 ms, set with `--suggest-budget`). Never report a hint as proved or apply it automatically. A solver-checked safety condition still needs domain review.

## Check specification strength

Run ordinary proofs first. For important pricing, eligibility or authorization
boundaries, suggest [mutation testing over MCP](https://onurgumus.github.io/DotNetProve/reference/mcp.html#check-specification-strength)
as an optional follow-up. Keep it separate from routine verification.
Use `mutate_project` with the saved project path and implementation method,
or `mutate_contracts` with the callee method. Start with one method to limit
cost. Pass `widths: [32,64]` when both matter. If the tools are unavailable,
use the matching CLI commands in the table. Check `errors` and the returned rows
even when `expectationsMet` is false. An empty report leaves the question open.
For an uncovered guarantee, inspect `uncheckedCallers` and their reasons.
These callers provide no proof that the guarantee is required or redundant.

Use `--budget <ms>` for either CLI mutation mode. Treat `partial` reports and
inconclusive rows as unresolved. For static leaf methods returning integers
or Booleans, inspect
`mutations` for each selected width. A surviving change has a distinguishing
input even though its direct Boolean specs still prove. Check that input
against the intended domain and add an independent requirement if justified.
Rebuild and rerun both commands. A killed change has a failing spec. An
equivalent change needs no distinguishing test. Report uncovered and
inconclusive results separately. Check that the compiled assembly contains a
direct `[Prove]` call, especially with F# inlining. Killing every generated
change leaves untested operations and indirect callers open.

For [contract dependencies](https://onurgumus.github.io/DotNetProve/topics/spec-strength.html#which-guarantees-do-callers-need),
build with `CONTRACTS_FULL`. Use `--mutate` to check body edits against
unchanged contracts and direct specs. Use `--mutate-contracts --only Discount
--report json` to omit individual `Ensures` clauses in callers. Inspect
`contracts[].callers` at each width. A required clause prevents a failure
under a weaker summary. That failure can be impossible for the real body.
A preserved proof covers just the observed callers and one omission at a
time. For an invariant-only failure in a caller without nested loops,
contract mutation retries the failed checks from entry for up to two
iterations. A failure there can establish `required`. If the result stays
`inconclusive`, inspect the invariant and the individual caller messages.
Keep `Requires` and the intended public guarantees intact.

## Proof shims

When a dependency blocks a proof and a model is justified, use the
[CLI shim option](https://onurgumus.github.io/DotNetProve/topics/shims.html) with the real application
and original dependency available. Keep the model separate. Identify any
omitted effects and test a faulty example. Report the `shims` list and
`conditional` status explicitly. A reachability witness under a shim
describes the model. Counterexamples also depend on the model.
A successful model run leaves the real library behavior unverified.

## Trusted assumptions

An `Assume` in a Boolean spec's body states which inputs the claim covers.
Elsewhere it is [taken on trust](https://onurgumus.github.io/DotNetProve/topics/assumptions.html)
unless the prover establishes it. Read `checks[].assumptions` for the method
and source. To remove one, turn it into a `Requires`, check the value at run
time or state the restriction in the spec. Treat `PROVE011` as a broken proof,
since any claim after a contradictory assumption proves. In F# Release
builds an `origin` of `inlined` marks a helper's `Assume` copied into the spec.
A copied `Requires` or guard fails as
`breaks a Requires inlined from a helper` unless the caller establishes it.
`unknown` means the compiled source was not found or does not settle it.
Write the clause as `Contract.Requires` or `Prove.Assume`, prove from the build
checkout or put `MethodImplOptions.NoInlining` on the helper.

## Trusted contracts

Use [AssumeContract](https://onurgumus.github.io/DotNetProve/topics/trusted-contracts.html)
for a method the prover can't read, such as a remote call:

```csharp
[AssumeContract("ExternalScoring::Calculate")]
static int Scoring(int customer)
{
    Contract.Requires(customer > 0);
    Contract.Ensures(Contract.Result<int>() >= 0 && Contract.Result<int>() <= 100);
    return 0;
}
```

Use a static witness. Include the receiver first for instance targets and
name closed generic calls like `Client::Echo<Int32>`. Supported records,
unions, options and results can appear in the signature. State a task's
contract on its awaited value. In a [checked task](https://onurgumus.github.io/DotNetProve/topics/trusted-contracts.html#check-call-sites-across-an-await),
use a direct await and recheck mutable state. The check covers normal
resumptions, leaving faults, cancellation and termination open. For a
`normalReturn` assumption, report which collection call must succeed. Recheck
mutable state after a dictionary assignment because its comparer may run
user code.

The contract body must return one result that meets the `Ensures` for every
allowed input. If it can't, the contract is impossible. Fix the contract and
never add an `Assume` to its body.

A proof of the contract says nothing about the target. Report each
`trustedContract` in `checks[].assumptions` and suggest a test of the real
method. Add `OpaqueDeterministic` only if equal inputs always give equal
results, and `NoThrow` only if the target never throws. A workflow witness is conditional on the trusted model. Keep an F# target in your own code callable with
`MethodImplOptions.NoInlining`.

## Opaque calls and workflow mutations

For a static helper whose arguments and result are strings, bools, chars,
integers or enums, use
[OpaqueDeterministic](https://onurgumus.github.io/DotNetProve/reference/fsharp.html#opaque-deterministic-helpers)
only when purity, totality and repeatable results are justified.
In F# put `[<OpaqueDeterministic; MethodImpl(MethodImplOptions.NoInlining)>]`
on the helper after opening `System.Runtime.CompilerServices`. This also
allows a caller marked only `[<Pure>]` to prove conditionally. For a
single spec use `[<Prove; OpaqueDeterministic("Rotation::fingerprint")>]`,
or the same attribute next to `StateMachine` or `Reachable`.
For a whole proof call use `--opaque Rotation::fingerprint` or pass
`opaque: ["Rotation::fingerprint"]` to `prove_temporary` or `prove_project`.
Check the helper's own verdict separately. A run-wide override affects
only those specs. `NoThrow` and contract methods still run the real helper.
Check the compiled name and keep the call visible in Release. An inlined
body generally loses its marker. Report the conditional status and the
named helper, even for a counterexample. Check `opaqueAssumptions` for
helpers used indirectly through contracts. A caller that needs this
assumption cannot justify a stronger precondition in discovery.
Keep `MustThrow` separate from opaque helpers. Use a concrete helper for
verified suggestions and contract mutation. For `Reachable` inspect the
[conditional witness](workflows.md). Equal arguments give equal results.
Distinct ones may too, and nothing else is known about a result. Name an
overload by the full signature that the error lists. Use `Deterministic` to check a
supported implementation directly.
For a workflow, only report a counterexample when the calls agree across
the entire history. A skipped consistency check leaves the rule open.

For [workflow guard mutations](https://onurgumus.github.io/DotNetProve/topics/spec-strength.html#workflow-guard-mutations),
select the transition in `mutate_project`. Check `killedBy`, the failing
history and `unresolved` per edit. An `undetected` change can be equivalent.
