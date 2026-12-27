# Feature 032: packages that a project can use

## Problem

`dotnet pack src/Goodb.SourceGeneration` fails with NU5017, and no project outside of this repository can use
Goodb: the generator is wired by a `ProjectReference` that each project writes, and so are the `.goql` files
(`AdditionalFiles`) and the properties that the generator reads (`CompilerVisibleProperty`).

## What an application does

```xml
<PackageReference Include="Goodb.Provider.Sqlite" Version="0.1.0-preview.1" />
```

and writes `.goql` files. Nothing else. `dotnet tool install Goodb.Tool` gives the `goodb` command.

A library that only has a schema refers to `Goodb.Abstractions` and `Goodb.SourceGeneration` instead.

The packages are **not published**. This feature makes them; publishing them is the owner's.

## Packages

| Package | Content | Depends on |
|---|---|---|
| `Goodb.Abstractions` | `lib/net10.0` | |
| `Goodb.Language` | `lib/net10.0` (031, piece C) | |
| `Goodb.SourceGeneration` | `analyzers/dotnet/cs`, `build/`, `buildTransitive/`, no `lib` | |
| `Goodb.Core` | `lib/net10.0` | Abstractions, SourceGeneration |
| `Goodb.Provider.PostgreSql` | `lib/net10.0` | Abstractions, Core, Npgsql |
| `Goodb.Provider.Sqlite` | `lib/net10.0` | Abstractions, Core, Microsoft.Data.Sqlite.Core, SQLite bundle |
| `Goodb.Spatial.PostgreSql` | `lib/net10.0` | Provider.PostgreSql, NetTopologySuite |
| `Goodb.Migrations` | `lib/net10.0` | Abstractions, Language |
| `Goodb.Tool` | .NET tool, command `goodb` | (self-contained folder) |

## Requirements

- **FR-001** `dotnet pack Goodb.slnx` makes the packages above and no other.
- **FR-002** An application that refers to a provider package only runs the generator, also when the provider comes
  through a class library of the application. NuGet's default `PrivateAssets` is `contentfiles;analyzers;build`,
  which keeps analyzers and build files from whoever refers to the package
  ([Controlling dependency assets](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#controlling-dependency-assets)),
  and `dotnet pack` writes that as `exclude="Build,Analyzers"` on a dependency. So `src/Directory.Build.props` sets
  `PrivateAssets="none"` for every reference between projects of `src`, and the proof of FR-008 reads the edges on the
  way to the generator in the packages themselves.
  **Observed** with SDK 10.0.405: without it, the application still imports `buildTransitive/` and still runs the
  generator. That is more lenient than what the documentation says, and nothing here relies on it.
- **FR-003** Every `.goql` file of the project folder, outside of `bin`, `obj` and folders that start with a dot,
  reaches the generator. A file that the project lists itself in `AdditionalFiles` is not added again.
  `EnableDefaultGoodbItems=false`, or `EnableDefaultItems=false`, turns this off. A file that is taken away compiles the
  project again, listed or not.
- **FR-003a** A `.goql` file that a project lists itself has the namespace of its folder in the project, also when the
  project is reached through a symbolic link and the file is listed by a relative path.
- **FR-003b** What is generated for a schema compiles with `Goodb.Abstractions` only: a library that has nothing else
  gets neither the engine nor a database driver.
- **FR-004** The package makes `RootNamespace`, `ProjectDir` and `GoodbNamingConvention` visible to the generator.
- **FR-005** `goodb migration create` works in a project that uses the packages.
- **FR-006** Every package has the version of `Directory.Build.props`, a readme, the repository, a symbols package
  (`snupkg`) and a deterministic build. No key, account or signature.
  The generator is the exception to `snupkg`: NuGet collects symbol files only for a package with build output
  (`IncludeBuildOutput`), so its symbols are embedded in the assembly.
- **FR-006a** A package that reads internals of another (`InternalsVisibleTo`) asks for exactly its version, as
  `Goodb.Core` of `Goodb.Abstractions` and `Goodb.Migrations` of `Goodb.Language`: with another one it would fail only
  when it runs. `src/Directory.Build.props` says it for all, at pack, and `verify.sh` reads it from the packages.
- **FR-007** Every package declares the licence of the repository, MIT (`LICENSE`), as an SPDX expression.
- **FR-008** `tooling/packaging/verify.sh` packs into a local folder, makes projects outside of the repository that
  have that folder as their only source of Goodb, and checks: the declared licence, build, run, publish with Native AOT without a
  warning, a migration created by the installed tool, a schema through a class library, a library that only has a
  schema with an application that uses it, an application for .NET 11 with both providers, a project that has `Goodb.Migrations` alone, a listed file (also behind a symbolic link), a file that is taken away, and
  the property that turns the files off. CI runs it as a job of its own.

## Not in this feature

Publishing, a publishing workflow, reserved names, signing, a package icon, API compatibility baselines, and exact
version ranges between the other Goodb packages: there a dependency states a minimum, so an application can mix versions
once there are two of them.
