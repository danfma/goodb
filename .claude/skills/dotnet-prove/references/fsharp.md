# F# contracts on a function and its caller

Include `annotations/Prove.fs` once before files that use the markers.
Keep its `namespace global` and `NoInlining` declarations. Use the matching
checkout or run `dotnet prove annotations fsharp` in the project directory.
For CLI 0.1.19 use [Prove.fs from that release](https://github.com/OnurGumus/DotNetProve/blob/v0.1.19/annotations/Prove.fs).
Append `CONTRACTS_FULL` only in the proof build, as shown in the
[contract setup](https://onurgumus.github.io/DotNetProve/how-to/specs.html#set-up-contracts).

```xml
<ItemGroup>
  <Compile Include="Prove.fs" />
  <Compile Include="Pricing.fs" />
</ItemGroup>
```

For fieldless unions use `=`, `<>` or pattern matching. To assume a helper
is pure, total and deterministic without editing its project, put
`[<Prove; OpaqueDeterministic("Rotation::fingerprint")>]` on the spec.
For a helper-side marker, add `MethodImpl(MethodImplOptions.NoInlining)`
on the helper so its call survives Release optimization. See
[opaque calls](checks.md) for MCP and CLI options.

Suppose the API accepts nonnegative totals in cents and gives a 20% discount
rounded down. For discount `d`, the total must lie between `5d` inclusive and
`5(d + 1)` exclusive. Widen before doing arithmetic in the contract.
The calculation must leave existing state alone, never throw on valid
inputs and avoid intermediate overflow.

```fsharp
module Pricing

open System.Diagnostics.Contracts

[<Pure; NoThrow; NoOverflow>]
let discount (total: int) =
    Contract.Requires(total >= 0)
    Contract.Ensures(5L * int64 (Contract.Result<int>()) <= int64 total)
    Contract.Ensures(int64 total < 5L * (int64 (Contract.Result<int>()) + 1L))
    total / 5

let netPrice (total: int) =
    Contract.Requires(total >= 0)
    Contract.Ensures(Contract.Result<int>() >= 0 && Contract.Result<int>() <= total)
    total - discount total
```

Check `--only discount` and `--only netPrice` with that capitalization, then
the full assembly. The caller establishes the input requirement and uses
the rounding guarantees to prove its own bounds. Both functions are
checked directly.

Try each fault separately to see which guarantee catches it.

- Returning `total / 4` breaks the rounding postcondition at four cents,
  even though the net price stays in range.
- Computing `total * 20 / 100` violates `NoOverflow` at `107374183` cents.
  The product overflows before division.
- Calling `discount (total - 1)` breaks the precondition at zero.
  Fix the call and keep zero in the caller's domain.

## Transfer a buffer or lend it for a call

Use a separate `Buffers.fs` module after the markers. In this API,
`prepare` takes ownership and returns the prepared buffer. `stamp` only
needs temporary write access. `view` returns a shared reference that
depends on its input. Keep the calls visible in Release with `NoInlining`.

```fsharp
module Buffers

open System.Runtime.CompilerServices

[<MethodImpl(MethodImplOptions.NoInlining)>]
let stamp ([<BorrowedMut>] data: byte[]) =
    if data.Length > 0 then data[0] <- 1uy

[<MethodImpl(MethodImplOptions.NoInlining)>]
[<return: BorrowedFrom("data")>]
let view ([<Borrowed>] data: byte[]) = data

[<MethodImpl(MethodImplOptions.NoInlining)>]
[<return: Owned>]
let prepare ([<Owned>] data: byte[]) =
    stamp data
    data

[<CheckOwnership>]
let readHeader (initial: byte) =
    let original = [| initial |]
    let ready = prepare original
    let saved = view ready
    saved[0]
```

Check all four functions. Try each change separately in `readHeader`.

- Use `view original` after the transfer. Only `ready` owns the buffer now.
- Insert `stamp ready` just before `saved[0]`. The mutable borrow
  invalidates the earlier view. Take a new view after the edit.

The example accepts any initial byte. In the tested Release build,
`Array.zeroCreate<byte> 1` and the constant literal `[| 0uy |]` emitted
an unsupported library call and `ldtoken`, respectively. If the actual
caller gets either diagnostic, its ownership check remains unresolved.
