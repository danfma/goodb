# The language server in Zed

It shows the diagnostics of the build in `.goql` files and migrations while they are written. In `.goql` files it also
colors the names by what they are, goes to the declaration of a name (**editor: go to definition**) and shows what
there is to know of it under the cursor (**editor: hover**): the declaration, the column of a member, the type of a
`let`, the C# signature of a query or mutation. It also [completes](#completion) what you write there, and
[finds where a name is used](#where-a-name-is-used-and-what-a-file-declares).

The language server (`Goodb.LanguageServer`) is on nuget.org from `0.1.0-alpha.2`, with a native package for each platform
(`linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, `win-x64`, `win-arm64`, and a managed `any` fallback). The Zed
extension is not published yet, so it still comes from a clone of the repository.

## 1. The server

Choose one.

**A local .NET tool** of your project, which pins the version of the server beside the one of the packages:

```sh
dotnet new tool-manifest
dotnet tool install Goodb.LanguageServer --prerelease
```

Open that folder in Zed, not one of its subfolders: the extension looks for the manifest at its root.

To install it globally instead (put `~/.dotnet/tools` in your `PATH`):

```sh
dotnet tool install -g Goodb.LanguageServer --prerelease
```

**From a clone of the repository** (needs the .NET 10 SDK and what Native AOT needs: clang and zlib on Linux, the Xcode
command line tools on macOS):

```sh
dotnet publish src/Goodb.LanguageServer -c Release -r osx-arm64 -o ~/goodb-language-server
```

Use the identifier of your machine (`linux-x64`, `win-x64`, …; `dotnet --info` says it). Then either put the folder in
your `PATH`, or name the executable in the settings of Zed, or of the project in `.zed/settings.json`:

```json
{ "lsp": { "goodbql": { "binary": { "path": "/full/path/to/goodb-language-server" } } } }
```

To pack and install the local tool from a clone instead of nuget.org:

```sh
dotnet pack src/Goodb.LanguageServer -c Release -o ~/goodb-packages
dotnet pack src/Goodb.LanguageServer -c Release -o ~/goodb-packages -r osx-arm64
```

and in the folder of your project:

```sh
dotnet new tool-manifest
dotnet tool install Goodb.LanguageServer --prerelease --add-source ~/goodb-packages
```

## 2. The extension

Zed compiles it, which needs [`rustup`](https://rustup.rs). In Zed, run **zed: install dev extension** and choose
`tooling/zed-goodbql`. See its [README](../../tooling/zed-goodbql/README.md) for how the grammars are pinned.

## 3. See that it works

Open a `.goql` file and write a member of a type that does not exist:

```
entity User {
  id: Int @primary;
  boss: Nobody;
}
```

`Nobody` is underlined with the message of the build. When nothing happens, **zed: open language server logs** shows
what the server wrote, and the status bar why it did not start.

## Completion

While a `.goql` file is written, also while it does not parse, Zed offers what may stand at the cursor: declarations,
types, annotations, entities, the members of a row, the names in scope, the clauses that may follow, the members that a
shape, a `set` or an `insert` does not have yet. In a comment or a string there is nothing to offer, and migrations have
no completion yet.

The list opens as you type, and after `.`, `@` and `:`. **ctrl-space** asks for it (**editor: show completions**). On
macOS that shortcut may be held by the system, which changes the input source with it: turn it off in **System Settings →
Keyboard → Keyboard Shortcuts → Input Sources**, or bind **editor: show completions** to another key in Zed.

After `insert Order o`, the first item is a body with every member that the entity requires, with a stop at each value.

## Where a name is used, and what a file declares

In `.goql` files, with the default keys of Zed:

| What | How | macOS | Linux |
|---|---|---|---|
| Go to the declaration | **editor: go to definition** | `f12` | `f12` |
| Show what a name is | **editor: hover** | `cmd-k cmd-i` | `ctrl-k ctrl-i` |
| Every use of a name in the project | **editor: find all references** | `alt-shift-f12` | `alt-shift-f12` |
| The uses in the file | highlighted as the cursor rests on the name | | |
| What the file declares | **outline: toggle** | `cmd-shift-o` | `ctrl-shift-o` |

The references of a member that comes from a `trait` or an `abstract entity` are those of every entity that takes it.
Nothing is found of a name that no file declares (a value type, an annotation, a method), inside the SQL of a `sql`
block, or in migrations.

Zed makes the outline from the highlighting grammar until you ask for that of the server, which nests the members in
their entities and the units in their groups. Add to your settings, or to the project's `.zed/settings.json`:

```json
{ "languages": { "GoodbQL": { "document_symbols": "on" } } }
```

## What it does not read

The server does not run MSBuild, so two settings of a project limit it. Both are said in its log (**zed: open language
server logs**).

- `EnableDefaultGoodbItems` set to `false` (see [Naming and generated code](naming-and-generated-code.md)): the project
  lists its files, which the server does not read, so it says nothing of that project, neither diagnostics nor colors.
- Several `.csproj` in one folder: only the first by name counts for the server.

It does not read C# either: it says nothing of a type that a [`@csharp`](custom-types-and-database-features.md#types-of-your-own-in-c)
annotation names and that does not exist. The build does.

## 4. Turn on the colors of the server

Zed does not use the colors of a language server until you ask it to. Add this to your settings, or to the project's
`.zed/settings.json`:

```json
{ "languages": { "GoodbQL": { "semantic_tokens": "combined" } } }
```

`combined` lays what the server knows over the highlighting of the extension: a name that the server does not resolve,
and everything that is not a name, keeps the color it had. Do not choose `full`, which turns the highlighting of the
extension off. If the colors do not change, run **editor: restart language server**.

In the query below, `owner` is the value of a `let` and takes the color of one, also in `select owner`, where the
highlighting alone takes it for the alias of a row:

```
query longest_name() {
  from u in User
  select { longest = (from b in Book let owner = b.owner.name select owner).Max() }
}
```
