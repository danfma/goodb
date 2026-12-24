# Check a race or deadlock

1. Identify what callers share and which outcome would be wrong. Check
   return values as well as final fields. Two callers can both report
   success even when the final stock looks valid. Pick the worker count
   that exposes contention, such as three callers for two free slots.
2. Use a synchronous static Boolean `[ConcurrentProve]` or `[<ConcurrentProve>]`
   spec. Construct the shared receiver once. Pass two to four delegates
   to one `Prove.Concurrent` or `Prove.ConcurrentAsync` call. Use real worker
   methods. Put justified assumptions on `int` and `bool` inputs at entry.
   Check [supported synchronization](https://onurgumus.github.io/DotNetProve/how-to/concurrency.html#supported-synchronization)
   and [async coverage](https://onurgumus.github.io/DotNetProve/how-to/concurrency.html#async-coverage). A delay,
   external I/O or overlapping child tasks cannot be modeled by silently
   replacing them with `Task.Yield()`.
3. Follow the [MCP race walkthrough](https://onurgumus.github.io/DotNetProve/reference/mcp.html#check-a-race-and-its-fix).
   Call `prove_project` with the **spec name** or `prove_temporary` with a
   complete source file against a public API. With the CLI, select the spec via `--only` and use
   `--report json` for the same fields.
4. Check each method, width and status. Report `checks[].concurrency`,
   the starting state and the property. For a refutation read the `inputs`
   and `steps` in `problems[].schedule` together. Identify which
   reads, yields, resumptions and writes explain the result. For a deadlock
   read `problems[].message` for each wait site and lock owner in the cycle,
   even if another worker can progress. Older reports may only have the
   text in `counterexample`. Automatic replay skips concurrent schedules.
5. When asked to fix the code, rerun with the same shared objects, worker
   count, domain and postcondition. A proof covers those interleavings
   under sequential consistency. Weak memory and extra callers remain
   outside the claim. Unsupported operations and [exploration limits](https://onurgumus.github.io/DotNetProve/how-to/concurrency.html#what-the-proof-covers)
   leave it unresolved.
