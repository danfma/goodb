# Exception contracts and cancellation

For [typed exception checks](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#allowing-specific-exceptions), test guards even when they precede `Ensures`. Postconditions must be safe to evaluate on normal returns. Check object invariants on escaping throws and count modeled exception creation under `NoAlloc` even when caught.

For [.NET exception handlers](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#catching-exceptions), check which exceptions escape after C# `catch` or F# `with` runs. Test the fallback result separately. A handler can catch a subclass and rethrow its original type. Custom filters and `finally` remain unresolved. Native Zero does not run ordinary catch handlers.

## Zero and cancellation

For [Zero Catch.Run](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#recovering-with-zero-catch.run), check each target with its own core library and SDK references. Test the error and the result together. On failure, `out` gets the default value and `ref` keeps earlier writes. On WebAssembly, check the selected core for recovery support and the host for `try_table`. SDK 0.25.0 and earlier terminate on a throw. Leave unsupported callbacks and uncertain processor fault recovery open.

For [Zero Catch.RunAsync](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#awaiting-zero-catch.runasync), await the call directly in a static `Task<bool>` spec. Check a factory throw and a fault after `Task.Yield()` separately. WebAssembly can consume a completed task but cannot suspend. Use a synchronous wrapper to check a rethrow with exception attributes. A sequential proof leaves scheduling open.

For [cancellation](https://onurgumus.github.io/DotNetProve/topics/exceptions.html#checking-cancellation), use a Boolean input to check both fixed token states. Zero can inspect a returned `Task.FromCanceled` on WebAssembly. Awaiting it inside the callback throws `TaskCanceledException`, and a requested token's `ThrowIfCancellationRequested()` throws `OperationCanceledException`. Both require recovery support on WebAssembly. Use the exact escaping type for `Throws` and `MustThrow`. Leave live sources, timers and registrations open.

## Discover and verify exception contracts

To infer [Throws or NoThrow](https://onurgumus.github.io/DotNetProve/topics/discover-contracts.html#discovering-contracts), use `--suggest` with the relevant widths. Review the full list as one declaration. It covers the existing domain, including failures of recognized argument guards when inferring exception types. A list cannot establish `MustThrow`. Rebuild and rerun discovery after accepting a precondition. Discovery withholds suggestions that depend on a separate contract proof.

For [exception contracts over MCP](https://onurgumus.github.io/DotNetProve/reference/mcp.html#check-exception-contracts),
check that the server advertises `NoThrow`, `Throws` and `MustThrow`.
Read `discover_rules` suggestions in `discovery.methods[].suggestions`.
Keep the complete `Throws` list. Verify rejection with a separate
`MustThrow` spec on the invalid inputs using `prove_temporary` or
`prove_project`. Confirm that each named check appears at every requested
width. Older servers can silently omit these checks.
