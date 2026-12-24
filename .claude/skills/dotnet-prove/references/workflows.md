# Business rules and workflow histories

For [business rules](https://onurgumus.github.io/DotNetProve/how-to/business-rules.html), distinguish a decision on
one input, a property of every reachable history, and the effects of a command.
For discovery, start with the real transition and initial state. For a stated
requirement, write an independent check even when discovery omits it.

## Discover and check rules

For [business invariant discovery](https://onurgumus.github.io/DotNetProve/topics/discover-contracts.html#discovering-business-invariants), run `--suggest --only Apply --suggest-initial Pending` on a workflow, using its actual method and initial state. If you omit the start, confirm the named zero enum value, first declared F# union case or record returned by `initial ()`. For record workflows, inspect the starting fields and review inferred relationships such as requester and approver being different. Review **Invariant** findings and **Witness** paths against the intended policy. Use `--suggest-specs` for copy-only candidates, then compile and prove accepted specs without discovery. For Boolean decisions, check the positive case separately from necessary conditions. An incomplete graph establishes no workflow rules.

Use `discover_rules` on an unannotated transition with the intended `initial`
state or initializer. Review `discovery.methods[].advice` for invariants,
witnesses, draft specs and incomplete results. Discovery alone cannot
establish the intended policy. Pass `widths: [32,64]` when both widths matter.
A workflow spec belongs in the same type or module as its step. Check the requested
method, width and individual statuses even when `expectationsMet` is true.
If a marker is missing or the server returns “No spec named”, confirm the
project and spelling, then use the matching checkout CLI. Use the CLI for
discovery or multiple widths when those options are absent from MCP.
See the [expense workflow](https://onurgumus.github.io/DotNetProve/reference/mcp.html#discover-and-verify-a-workflow).

## Replay a history or check a decision table

- **C# 15 unions** — Use an explicit [`StateMachine` spec](https://onurgumus.github.io/DotNetProve/topics/state-machines.html#guards-and-data-carrying-states)
  with a pure initializer for a `union` state. Cover `default(Command)`
  and decide whether an empty state is valid. A boxed default struct still
  matches its declared case. For `closed record` hierarchies use sealed
  cases. DotNetProve 0.1.11 and earlier skip native union workflows.
- **[Symbolic IDs](https://onurgumus.github.io/DotNetProve/topics/workflow-identities.html#symbolic-identities)** — Use `uint64` or an F# type abbreviation for arbitrary unsigned 64-bit IDs. For separation of duties check both the inequality and preservation of the original requester. Match user labels to their numeric IDs within each history. Incomplete identity coverage leaves the rule unresolved.
- **State machines** — Inspect the command history including an empty prefix. For [constructor guarantees and command histories](https://onurgumus.github.io/DotNetProve/topics/workflow-identities.html#constructor-guarantees-and-command-histories), check alternate constructors, copies and public `init` setters. Replay the stored values using valid construction and initialization steps. Consider `default(T)` for struct payloads. Reuse the same command instance when the witness says so. In nested command payloads, matching labels such as `#1` identify the same object across the history. Different labels require separate instances even when the fields agree. A failed transition reports the prior state. A seen command may have been ignored. The 256 reachable combination limit, unsupported code and unknown answers leave the claim unresolved. Start with the rule alone. The prover can infer and verify [integer bounds](https://onurgumus.github.io/DotNetProve/topics/workflow-invariants.html#automatic-bounds-for-workflow-states) on state fields and [comparisons across nested payloads](https://onurgumus.github.io/DotNetProve/topics/workflow-invariants.html#comparing-fields-and-nested-payloads) in the same case. Check the null case separately when a bound includes a non-null condition. A hypothetical predecessor on a skipped check has unknown reachability. If a stronger fact is needed, add a [checked invariant](https://onurgumus.github.io/DotNetProve/topics/workflow-invariants.html#strengthening-a-workflow-with-a-checked-invariant) to the spec with `[<Invariant(nameof validState)>]` or `[Invariant(nameof(ValidState))]`. Supply a pure static Boolean helper of the state in the same module or type. Verify the annotated spec again. Each helper must hold initially and after every step. Check the named helper if the failure comes from it. An inconclusive induction followed by six commands without a witness leaves the claim open. A safety proof gives no eventual progress guarantee.
- **[Identity, retries and balances](https://onurgumus.github.io/DotNetProve/topics/workflow-identities.html#identity-retries-and-balances)** — Check distinct users and preservation of the original owner separately. Equality, inequality and three-field integer sums can be inferred in a data-carrying state case. Widen operands in the spec to catch wraparound. Run DotNetProve 0.1.8 or newer with `--infer --only <spec>` for additional field preservation checks. A missing preservation result leaves that claim open. Use an explicit edge rule to enforce it.
- **Event-sourced workflows** — A retry can preserve state and still request a duplicate write. Track the actual decision to persist in the step result and check it against the prior state. For a [finite model extracted from an aggregate](https://github.com/OnurGumus/DotNetProve/blob/main/experiments/fcqrs/README.md), list the sampled inputs and excluded effects. Replay a failing history through the real decision and fold functions when trusted. Keep the model proof separate from claims about arbitrary inputs or journal delivery.
- **Decision tables** — Review gap and overlap inputs, then rerun to check row reachability. Use concrete helpers. An opaque call leaves the table unresolved because separate rows could require incompatible helper results. An unreachable row is an error. A solver timeout leaves reachability unresolved. Keep distinct rules independent unless the policy explicitly gives them priority.

## Radio playlists and queues

For [radio playlists and a bounded queue](https://onurgumus.github.io/DotNetProve/how-to/business-rules.html#radio-playlists-and-a-bounded-queue),
try the real pure step first. Keep the immutable F# map and list fields.
Check a capacity predicate with `[Invariant]`, including the empty seed.
Test rejection while locked and FIFO order independently. For a simpler
model, prove initial agreement and check that projecting every real
successor agrees with the model step on the projected inputs. State which
effects and payloads the projection omits.

For an existential state predicate use `[<Reachable(nameof step, nameof initial)>]`
or `[Reachable(nameof(Step), nameof(Initial))]` on the Boolean function of
state. Read the `reachable` witness, including the empty history.
Transitions and the goal predicate must run safely even after the first
witness. Supply a checked invariant if induction needs a bound. A
`conditional` witness with `opaqueAssumptions` requires the goal to hold
for the same commands across all allowed helper interpretations. For F#
`Choice` commands, preserve the reported reuse of command instances when
replaying a witness. Equal payloads alone do not imply reuse.
Different return paths may satisfy the same goal. The displayed state is
one example. If a candidate needs a particular helper output, the prover
tries other inputs at the same depth within a limited budget, then
tries longer histories, up to six commands, within a fixed amount of solver
work. A confirmed witness settles the goal even if another candidate is
undecided. The separate safety check must still succeed and can expose a
later failure. The work limit never shortens that check. Approximate sequence searches and
approximate record filters leave reachability unresolved.
`unreachable` requires a complete exclusion proof. A skipped search without
a witness leaves reachability open. For a transition failure, replay the
last command from the named prior fields.
Check exception contracts separately from `[Reachable]`. A violated
`[Invariant]` is a failure even if the predicate is also the goal or
the violation occurs after the first witness. An inconclusive invariant
check leaves the result unresolved.

If discovery examines a method and finds no rules, read `No suggestion`
in `discovery.methods[].advice`. Inspect failed trials and dependencies
before writing a separate spec for the intended behavior.
