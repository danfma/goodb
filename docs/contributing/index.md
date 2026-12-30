# Contribute To Goodb

This section is for contributors building, testing, and evolving Goodb itself. For using Goodb in an application, start with [Getting started](../getting-started.md).

Before changing code, read [`AGENTS.md`](../../AGENTS.md) for the project map, commands, and conventions, and the subject-specific notes in [`contributing/`](../../contributing) — both stay at the root of the repository beside the code.

## Prerequisites

- .NET 11 SDK. The repository `global.json` currently pins SDK `11.0.100` with `latestFeature` roll-forward. Packages target `.NET 10` (`net10.0`), while the test suites run on `.NET 11`.
- Docker for PostgreSQL provider and conformance tests.
- Node.js 22 or later to build and test the documentation site.

## Build And Test The Repository

From the repository root:

```sh
./build.sh build
```

If the repository has not been restored yet and the build reports a missing `project.assets.json`, run:

```sh
./build.sh restore
./build.sh build
```

Run the full test solution (matches CI; requires Docker for PostgreSQL suites):

```sh
dotnet test --solution Goodb.slnx
```

Or use the repository script:

```sh
./build.sh test    # runs the already-built Release test suites; PostgreSQL suites need Docker
./build.sh all     # restore, build, and run all test suites; PostgreSQL suites need Docker
```

## Packing From Sources

To test local changes as NuGet packages in a separate project, pack the solution into a local folder:

```sh
dotnet pack Goodb.slnx -c Release -o "$PWD/feed"
```

Put a `nuget.config` beside `feed` (above your test project) mapping `Goodb.*` to the local feed:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="goodb" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="goodb">
      <package pattern="Goodb.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

After repacking changed sources under the same version, delete the cached `goodb.*` folders from your global packages cache (`dotnet nuget locals global-packages --list`).

To test local changes to `Goodb.Tool`, install it from that local feed (`dotnet tool install --global Goodb.Tool --prerelease --configfile nuget.config`, or pack `src/Goodb.Tool` into a local folder and pass `--source` when not using `packageSourceMapping`).

### Building And Packing The Language Server From A Clone

Building `Goodb.LanguageServer` natively from a clone needs the .NET 11 SDK and the Native AOT toolchain (`clang` and `zlib` on Linux, Xcode command-line tools on macOS):

```sh
dotnet publish src/Goodb.LanguageServer -c Release -r osx-arm64 -o ~/goodb-language-server
```

Use the RID of your machine (`linux-x64`, `win-x64`, …; `dotnet --info` prints it). Put the folder on `PATH`, or point Zed to the binary in `.zed/settings.json`:

```json
{ "lsp": { "goodbql": { "binary": { "path": "/full/path/to/goodb-language-server" } } } }
```

To pack and install `Goodb.LanguageServer` as a local .NET tool from source:

```sh
dotnet pack src/Goodb.LanguageServer -c Release -o ~/goodb-packages
dotnet pack src/Goodb.LanguageServer -c Release -o ~/goodb-packages -r osx-arm64
```

Then in your test project folder:

```sh
dotnet new tool-manifest
dotnet tool install Goodb.LanguageServer --prerelease --add-source ~/goodb-packages
```

## Use The Existing Sample

The sample project lives at `samples/Goodb.Sample.Quickstart/`, with its schema, mutations, and queries in `samples/Goodb.Sample.Quickstart/schema/app.goql`.

Run it without any database server — it defaults to in-memory SQLite, applies the schema, inserts, loads, and queries:

```sh
dotnet run --project samples/Goodb.Sample.Quickstart
```

Set `GOODB_SAMPLE_DB` to a PostgreSQL connection string to run the same units on PostgreSQL:

```sh
GOODB_SAMPLE_DB="Host=localhost;Database=goodb;Username=postgres;Password=postgres" dotnet run --project samples/Goodb.Sample.Quickstart
```

## Documentation Site

`docs/` builds as a static VitePress site with search, in English and Brazilian Portuguese (`docs/pt/`), published by `.github/workflows/pages.yml` on pushes to `main` and after a release. The root is built from the latest release tag (or a `docs-v<version>` branch) and `next/` is built from `main`. A correction to published documentation waits for the next release unless its commit is also on a branch `docs-v<version>` (such as `docs-v0.1.0-alpha.2`); pushing to that branch does not start the workflow automatically — run `.github/workflows/pages.yml` from `main` to rebuild the root from it.

From `docs/` (Node.js 22+):

```sh
cd docs
npm ci
npm run dev                       # http://localhost:5173/goodb/, reloads while you write
npm run build && npm run preview  # both parts, as CI builds them; needs the release tags
npm test && npm run check         # sidebar, links, audience rules, translations, diagnostics, benchmarks
```

The build fails on any link to a missing page or anchor. A new page under `docs/` needs an entry in `docs/.vitepress/sidebar.mjs` (enforced by `npm test`), and every `ORM…` diagnostic descriptor in `src/Goodb.Language/Diagnostics/` needs an example in `docs/diagnostics/examples/` or an entry in `docs/diagnostics/missing-examples.txt` (enforced by `npm run check`; diagnostic pages are generated at site build time and are not committed).

`npm run check` fails when a translation changes a fenced code block and warns when its English page changed after translation. After translating or updating a page under `docs/pt/<page>`, run `npm run record -- <page>`.

Whoever renames, splits, or removes a page of `docs/` updates `docs/pt/` without translating anything:

- **Renamed**: move `docs/pt/<page>` to the new path and rename its key in `docs/pt/translations.json`, keeping the version it was translated from.
- **Split**: the translation stays with the page that keeps the name, or follows the part it translates, as for a rename.
- **Removed**: delete `docs/pt/<page>` and run `npm run record`, which drops records of pages that are gone.

Then update links from other `docs/pt/` pages; `npm run build` reports dead links.

## Further Reading

- [Architecture](architecture.md) — project map, dependency direction, generation pipeline, and provider boundary.
- [Design decisions](design-decisions.md) — rationale behind AOT-first, build-time SQL, flat entities, and explicit transactions.
- [SpecKit sources](speckit-sources.md) — trace documentation claims back to `specs/` and the project constitution.
- [Benchmarks and raw tables](benchmarks/index.md) — how to run the comparative suites and inspect full per-variant tables.
- [`AGENTS.md`](../../AGENTS.md) and [`contributing/`](../../contributing) — working conventions and subsystem notes in the repository.
