# Releasing Goodb

`.github/workflows/release.yml` publishes to nuget.org with
[Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing): GitHub proves which workflow
is running, and nuget.org answers with a key of one hour. No key is stored.

## Once

1. On nuget.org, *Trusted Publishing*, add a policy: repository owner `danfma`, repository `goodb`, workflow file
   `release.yml`, environment `release`. Let it push new packages and new versions of `Goodb.*`.
2. On GitHub, the environment `release` has a required reviewer and is limited to the branch `main`.
3. In that environment, the secret `NUGET_USER` is the name of the nuget.org profile (not the e-mail).

## Release

1. Wait for CI to pass on the commit of `main` to publish. The workflow refuses any other commit.
2. *Actions*, *Release*, *Run workflow*, on `main`, and choose the channel (`alpha` by default). This is the first
   approval.
3. The job `pack` calculates the version, writes the release notes, and runs `verify.sh`, which packs and uses the
   packages from outside of the repository. Then `language-server` packs and smoke-tests `Goodb.LanguageServer` on each
   platform (`linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, `win-x64`, `win-arm64`, and `any`), and `assemble`
   gathers all packages into one folder and installs `Goodb.LanguageServer` from it. Meanwhile `older-versions` runs the
   tests of `tooling/ci/driver-tests.txt` on .NET 10 with each earlier Npgsql; nothing is published before they pass.
4. Read the version and the notes in the summary of the run. Then approve the environment `release`. This is the second
   approval. Rejecting it leaves everything built and verified without publishing anything.
5. The job `publish` creates the tag `v<version>`, sends the packages and their symbols (with the platform packages of
   `Goodb.LanguageServer` before its pointer package), and creates the GitHub release.

What is published is the list `published` in `verify.sh`, together with every platform package named in
`ToolPackageRuntimeIdentifiers` of `src/Goodb.LanguageServer/Goodb.LanguageServer.csproj`. A version that was sent to
nuget.org cannot be replaced or deleted, only unlisted.

## The version

GitVersion (`GitVersion.yml`) reads the commits since the last `v*` tag; the first release is `0.1.0`. While the major
version is 0, `feat:` and breaking changes raise the minor, anything else the patch. Mark a break with `!` in the
subject (or a `BREAKING CHANGE:` footer) and say what to change in `tooling/RELEASES.md`: a break that is only written
there does not reach the version. `+semver: major` in a commit message releases `1.0.0`.

Channels do not go backwards for one version: after a `beta` of `0.2.0` there is no `alpha` of it. To see a version
before running the workflow, on `main` with all tags: `dotnet tool restore --tool-manifest tooling/packaging/dotnet-tools.json && tooling/packaging/release-version.sh alpha`.

The version of `Directory.Build.props` is the one of local builds; a release does not use it.

## Release notes

The first release has a short text. Each one after it lists the `feat`, `fix`, `perf` and `docs` subjects since the one
before, breaking changes first (`cliff.toml`). A stable release lists what came since the stable one before it. Notes
cannot be edited before approval; edit the published release.

## When a run stops halfway

- **In `pack`, `language-server`, or `assemble`:** nothing was published and no tag exists. Fix the cause and run
  again (a transient runner failure in one platform of `language-server` can be retried with *Re-run failed jobs*).
- **In `publish`:** use *Re-run failed jobs* on that run. The tag on the same commit marks a resumed run, so packages
  already on nuget.org are skipped. The environment asks for approval again.
- **Do not start a new run to finish an old one** if `main` has moved: it gets the next version and leaves the old one
  incomplete. If nothing reached nuget.org and you give up on that version, delete its tag.
- If a tag is left without a GitHub release and a later version is released, the later notes start at that tag. Write
  them from the last release with `tooling/packaging/release-notes.sh <from-tag> <to-ref> <version>` and edit the
  release.
