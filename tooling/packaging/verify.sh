#!/usr/bin/env bash
# Proves that the packages work from outside of the repository (specs/032-packages): packs into a local folder and
# makes projects in a temporary folder that have it as their only source of Goodb. Publishes nothing.
#
# Needs the SDKs of .NET 10 and of .NET 11, and what Native AOT needs (clang and zlib on Linux). KEEP=1 keeps the temporary folder.
# GOODB_VERSION packs and proves that version in place of the one of Directory.Build.props. GOODB_PACKAGES is a folder,
# new or empty, that receives the packages that a release publishes, after everything passed.
set -euo pipefail

repository=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
# The real path: the temporary folder of macOS is behind a symbolic link, where NuGet loses the references between projects.
work=$(cd "$(mktemp -d "${TMPDIR:-/tmp}/goodb-packages.XXXXXX")" && pwd -P)
feed=$work/feed

# What a release sends to nuget.org from the main build: this list and no other (plus the per-platform packages of
# Goodb.LanguageServer, which release.yml builds on each platform). Spatial is not published yet.
published=(
  Goodb.Abstractions
  Goodb.Core
  Goodb.Language
  Goodb.LanguageServer
  Goodb.Migrations
  Goodb.Provider.PostgreSql
  Goodb.Provider.Sqlite
  Goodb.SourceGeneration
  Goodb.Tool
)

cleanup() {
  if [[ ${KEEP:-} == 1 ]]; then
    echo "Kept: $work"
  else
    rm -rf "$work"
  fi
}
trap cleanup EXIT

step() { printf '\n== %s\n' "$*"; }

fail() {
  echo "FAILED: $*" >&2
  exit 1
}

# Absolute before anything changes folder, and empty, so that no file of another run is published.
destination=
if [[ -n ${GOODB_PACKAGES:-} ]]; then
  mkdir -p "$GOODB_PACKAGES"
  destination=$(cd "$GOODB_PACKAGES" && pwd -P)
  [[ -z $(ls -A "$destination") ]] || fail "$destination is not empty"
fi

step "Pack"
version=${GOODB_VERSION:-$(dotnet msbuild "$repository/src/Goodb.Core/Goodb.Core.csproj" -getProperty:PackageVersion)}
dotnet pack "$repository/Goodb.slnx" -c Release -o "$feed" -p:Version="$version"

expected=("${published[@]}" Goodb.Spatial.PostgreSql)
diff <(printf "%s.$version.nupkg\n" "${expected[@]}" | sort) <(cd "$feed" && ls ./*.nupkg | sed 's|^\./||' | sort) ||
  fail "the packages are not the expected ones"
# The generator has its symbols inside its assembly, and the language server has none.
diff <(printf "%s.$version.snupkg\n" "${expected[@]}" | grep -vE 'SourceGeneration|LanguageServer' | sort) <(cd "$feed" && ls ./*.snupkg | sed 's|^\./||' | sort) ||
  fail "a symbols package is missing"

for package in "${expected[@]}"; do
  unzip -p "$feed/$package.$version.nupkg" "$package.nuspec" | grep -q '<license type="expression">MIT</license>' ||
    fail "$package does not declare its licence"
  bash "$repository/tooling/packaging/check-icon.sh" "$feed/$package.$version.nupkg" || fail "$package has no icon"
done

# Every reference on the way from a package to the generator hands over analyzers and build files, as NuGet documents
# it. The SDK is more lenient than that today, so the projects below would not notice if one of them stopped doing so.
# The references are read from the packages, so that a new one is checked without being listed here.

# dependencies <package>: the lines of its nuspec that depend on a package of Goodb.
dependencies() { unzip -p "$feed/$1.$version.nupkg" "$1.nuspec" | grep '<dependency id="Goodb\.' || true; }

dependency_id() { sed 's/.*<dependency id="\([^"]*\)".*/\1/' <<<"$1"; }

reaches_generator() {
  [[ $1 == Goodb.SourceGeneration ]] && return 0
  local dependency
  while IFS= read -r dependency; do
    [[ -n $dependency ]] && reaches_generator "$(dependency_id "$dependency")" && return 0
  done <<<"$(dependencies "$1")"
  return 1
}

for from in "${expected[@]}"; do
  # What gives an application a database has to give it the generator.
  case $from in
    Goodb.Core | Goodb.Provider.* | Goodb.Spatial.*)
      reaches_generator "$from" || fail "$from does not lead to the generator"
      ;;
  esac

  while IFS= read -r dependency; do
    [[ -n $dependency ]] || continue
    to=$(dependency_id "$dependency")
    reaches_generator "$to" || continue
    if grep -qE 'exclude="[^"]*(Build|Analyzers|All)' <<<"$dependency"; then
      fail "$from keeps analyzers or build files of $to from who refers to it: $dependency"
    fi
    # A list of what is handed over, when there is one, has both.
    if grep -q 'include="' <<<"$dependency" && ! grep -q 'include="All"' <<<"$dependency"; then
      for asset in Build Analyzers; do
        grep -qE "include=\"([^\"]*,)?$asset[,\"]" <<<"$dependency" ||
          fail "$from does not hand over $asset of $to: $dependency"
      done
    fi
  done <<<"$(dependencies "$from")"
done

# A package that reads internals of another, as InternalsVisibleTo of that one says, asks for exactly its version.
for from in "${expected[@]}"; do
  while IFS= read -r dependency; do
    [[ -n $dependency ]] || continue
    to=$(dependency_id "$dependency")
    grep -q "<InternalsVisibleTo Include=\"$from\"" "$repository/src/$to/$to.csproj" || continue
    grep -qF "version=\"[$version]\"" <<<"$dependency" ||
      fail "$from reads internals of $to and takes another version of it: $dependency"
  done <<<"$(dependencies "$from")"
done
# The two that there are, by name: the loop above finds nothing if the declarations are written another way.
for pair in Goodb.Core:Goodb.Abstractions Goodb.Migrations:Goodb.Language; do
  dependencies "${pair%:*}" | grep -qF "id=\"${pair#*:}\" version=\"[$version]\"" ||
    fail "${pair%:*} does not ask for exactly the version of ${pair#*:}"
done

# From here on: a cache of their own, so that no package of an earlier run stands in for one of this run.
export NUGET_PACKAGES=$work/cache

cat >"$work/nuget.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="goodb" value="$feed" />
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
EOF

# sdk <folder> <version>: which SDK builds what is in the folder, whatever others the machine has.
sdk() { echo "{ \"sdk\": { \"version\": \"$2\", \"rollForward\": \"latestFeature\" } }" >"$1/global.json"; }

sdk "$work" 10.0.200

# replace <file> <text> <by>: `sed -i` takes different arguments on Linux and on macOS.
replace() {
  sed "s|$2|$3|" "$1" >"$1.replaced"
  mv "$1.replaced" "$1"
}

# project <folder> <output type> <items> [<properties>]
project() {
  mkdir -p "$work/$1/schema"
  cat >"$work/$1/$1.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>$2</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>
    ${4:-}
  </PropertyGroup>
  <ItemGroup>
    $3
  </ItemGroup>
</Project>
EOF
}

package() { echo "<PackageReference Include=\"$1\" Version=\"$version\" />"; }

# From the folder of the projects: the current one chooses the SDK, and that of the repository is a later one. The
# project is named, not entered: one that is opened through a link would be known by its real path.
build() { (cd "$work" && dotnet build "$work/$1" -c Release -nodeReuse:false "${@:2}"); }

# ---------------------------------------------------------------------------------------------------------------------
step "An application: one package, one schema, one query, SQLite"
project Planner Exe "$(package Goodb.Provider.Sqlite)" "<PublishAot>true</PublishAot>"

cat >"$work/Planner/schema/app.goql" <<'EOF'
module app;

entity User {
  id: Uuid @primary;
  email: String;
}

mutation create_user(id: Uuid, email: String) {
  insert User u {
    u.id = id
    u.email = email
  }
}

query users_by_email(email: String) {
  from u in User
  where u.email == email
  select u
}
EOF

# Folders that are not of the project: a broken file in one of them must not be read.
for folder in bin obj .hidden; do
  mkdir -p "$work/Planner/$folder"
  echo 'this is not GoodbQL {' >"$work/Planner/$folder/stray.goql"
done

cat >"$work/Planner/Program.cs" <<'EOF'
using Goodb.Provider.Sqlite;
using Planner.Schema.App;

const string Database = "Data Source=planner;Mode=Memory;Cache=Shared";

await using var factory = GoodbSqlite.CreateSessionFactory(Database);
await GoodbSqlite.EnsureCreatedAsync(Database);
await using var session = await factory.OpenSessionAsync();
await session.CreateUser(Guid.NewGuid(), "ada@example.com");

foreach (var user in await session.UsersByEmail("ada@example.com"))
{
    Console.WriteLine($"found {user.Email}");
}
EOF

build Planner
[[ $(dotnet "$work/Planner/bin/Release/net10.0/Planner.dll") == "found ada@example.com" ]] ||
  fail "the application did not find what it wrote"
[[ -z $(find "$work/Planner/bin" -name 'Goodb.SourceGeneration.dll') ]] ||
  fail "the generator is in the output of the application"

step "The same application, published with Native AOT"
rid=$(dotnet --info | awk '$1 == "RID:" { print $2 }')
(cd "$work/Planner" && dotnet publish -c Release -r "$rid" -o "$work/aot" -nodeReuse:false) | tee "$work/publish.log"
if grep -E 'warning [A-Z]+[0-9]+' "$work/publish.log"; then
  fail "the publish has warnings"
fi
[[ $("$work/aot/Planner") == "found ada@example.com" ]] || fail "the native application did not find what it wrote"

step "A migration, created by the installed tool"
# As the guide says: from a folder below the one of nuget.config.
(cd "$work/Planner" && dotnet tool install Goodb.Tool --prerelease --tool-path "$work/tools")
(cd "$work/Planner" && "$work/tools/goodb" migration create --name init)
grep -qE 'email: String$' "$work/Planner/migrations/0001_init.goml" || fail "the migration does not have the schema"
(cd "$work/Planner" && "$work/tools/goodb" migration create | grep -q 'No schema changes') ||
  fail "a second migration found changes"
# The type of a column is written by Goodb.Language, one for each database.
for provider in postgres:UUID sqlite:TEXT; do
  (cd "$work/Planner" && "$work/tools/goodb" migration script --provider "${provider%:*}") >"$work/script.sql"
  grep -qi "\"id\" ${provider#*:}" "$work/script.sql" ||
    { cat "$work/script.sql"; fail "the tool did not write the table for ${provider%:*}"; }
done

step "The same application with internal types, published with Native AOT and migrated by the tool"
project Hidden Exe "$(package Goodb.Provider.Sqlite)" \
  "<PublishAot>true</PublishAot><RootNamespace>Planner</RootNamespace><GoodbAccessibility>internal</GoodbAccessibility>"
cp "$work/Planner/schema/app.goql" "$work/Hidden/schema/"
cp "$work/Planner/Program.cs" "$work/Hidden/"
# Only a property that reaches the generator makes the types internal; the program says which they are.
echo 'internal static class Seen { [System.Runtime.CompilerServices.ModuleInitializer] public static void Check() { if (typeof(Planner.Schema.App.User).IsPublic) throw new InvalidOperationException("public"); } }' \
  >"$work/Hidden/Seen.cs"
(cd "$work/Hidden" && dotnet publish -c Release -r "$rid" -o "$work/aot-hidden" -nodeReuse:false) | tee "$work/publish-hidden.log"
if grep -E 'warning [A-Z]+[0-9]+' "$work/publish-hidden.log"; then
  fail "the publish with internal types has warnings"
fi
[[ $("$work/aot-hidden/Hidden") == "found ada@example.com" ]] || fail "the native application with internal types failed"
(cd "$work/Hidden" && "$work/tools/goodb" migration create --name init)
grep -qE 'email: String$' "$work/Hidden/migrations/0001_init.goml" || fail "the tool did not read internal types"

step "The same application for .NET 11, with both providers, and the packages and the tool of .NET 10"
mkdir "$work/Later"
cp -R "$work/Planner/schema" "$work/Later"
sed -e 's|net10.0|net11.0|' -e "s|<PackageReference .*|&$(package Goodb.Provider.PostgreSql)|" \
  "$work/Planner/Planner.csproj" >"$work/Later/Planner.csproj"
# There is no PostgreSQL here: its provider is compiled into the executable and opens nothing.
{
  cat "$work/Planner/Program.cs"
  echo 'await using var other = Goodb.Provider.PostgreSql.GoodbPostgres.CreateSessionFactory("Host=localhost");'
} >"$work/Later/Program.cs"
sdk "$work/Later" 11.0.100
# The SDK is chosen by the current folder, not by the one of the project. `set -e` does nothing in what stands before `||`,
# so each of these is told on its own.
(cd "$work/Later" && dotnet publish -c Release -r "$rid" -o "$work/later" -nodeReuse:false | tee "$work/publish-later.log") ||
  fail "the application for .NET 11 is not published"
if grep -E 'warning [A-Z]+[0-9]+' "$work/publish-later.log"; then
  fail "the publish for .NET 11 has warnings"
fi
[[ $("$work/later/Planner") == "found ada@example.com" ]] || fail "the application for .NET 11 did not find what it wrote"
(cd "$work/Later" && "$work/tools/goodb" migration create --name init) || fail "the tool did not take a project for .NET 11"
grep -qE 'email: String$' "$work/Later/migrations/0001_init.goml" || fail "the migration of .NET 11 does not have the schema"

step "The language server, as a native tool of the project"
# What `dotnet pack` leaves names a package for each system; the one of this system is packed here, as a release does on
# each of them.
dotnet pack "$repository/src/Goodb.LanguageServer" -c Release -r "$rid" -o "$feed" -p:Version="$version" | tee "$work/pack-server.log"
if grep -E 'warning [A-Z]+[0-9]+' "$work/pack-server.log"; then
  fail "the publish of the language server has warnings"
fi
bash "$repository/tooling/packaging/check-icon.sh" "$feed/Goodb.LanguageServer.$rid.$version.nupkg" ||
  fail "Goodb.LanguageServer.$rid has no icon"
# The SDK notes, under its home, where the executable of a local tool is: in a home of its own, this run leaves no note
# of a folder that it removes, which would keep the same version from running anywhere else.
(
  export DOTNET_CLI_HOME=$work/home
  cd "$work/Planner" &&
    dotnet new tool-manifest &&
    dotnet tool install Goodb.LanguageServer --prerelease &&
    bash "$repository/tooling/language-server/smoke.sh" dotnet tool run goodb-language-server
) || fail "the language server of the tool manifest did not answer"

step "A project built against another build of Goodb"
# Only Goodb.Abstractions of another version, or of another commit, put where the project has it from. It is built
# from a copy of the sources, so that nothing of the repository is left at another version.
mkdir -p "$work/other/src"
cp -r "$repository/src/Goodb.Abstractions" "$repository/src/Directory.Build.props" "$repository/src/PACKAGE.md" \
  "$work/other/src/"
cp "$repository/Directory.Build.props" "$repository/Directory.Packages.props" "$repository/.editorconfig" \
  "$repository/global.json" "$repository/nuget.config" "$work/other/"
rm -rf "$work/other/src/Goodb.Abstractions/bin" "$work/other/src/Goodb.Abstractions/obj"
used=$NUGET_PACKAGES/goodb.abstractions/$version/lib/net10.0/Goodb.Abstractions.dll
cp "$used" "$work/abstractions.dll"

# use_abstractions <version> <commit>
use_abstractions() {
  dotnet build "$work/other/src/Goodb.Abstractions" -c Release -nodeReuse:false -p:Version="$1" \
    -p:SourceRevisionId="$2" -o "$work/other/$2"
  cp "$work/other/$2/Goodb.Abstractions.dll" "$used"
}

# The numbers of the assembly are the same: only what follows them tells the two apart.
later=${version%%-*}-preview.999
use_abstractions "$later" 1111111111111111111111111111111111111111
if (cd "$work/Planner" && "$work/tools/goodb" migration create --no-build >"$work/other.log" 2>&1); then
  fail "the tool took a project built against $later"
fi
grep -F "$later" "$work/other.log" | grep -qF "$version" ||
  { cat "$work/other.log"; fail "the message does not have both versions"; }

use_abstractions "$version" 2222222222222222222222222222222222222222
(cd "$work/Planner" && "$work/tools/goodb" migration create --no-build | grep -q 'No schema changes') ||
  fail "the tool refused a build of its own version from another commit"
cp "$work/abstractions.dll" "$used"

step "A file from outside of the project folder"
# Beside the project folder, one of them in a folder whose name starts with the one of the project.
mkdir -p "$work/common" "$work/SharingMore"
for schema in common/billing common/audit SharingMore/stock; do
  module=${schema#*/}
  printf 'module %s;\n\nentity Line {\n  id: Int @primary;\n}\n' "$module" >"$work/$schema.goql"
done
outside='<AdditionalFiles Include="../common/billing.goql" Link="Shared/billing.goql" />'
outside+='<AdditionalFiles Include="../common/audit.goql;../SharingMore/stock.goql" />'
project Sharing Exe "$(package Goodb.Provider.Sqlite)$outside"
cat >"$work/Sharing/Program.cs" <<'EOF'
Console.WriteLine(typeof(Sharing.Shared.Billing.Line).Namespace);
Console.WriteLine(typeof(Sharing.Audit.Line).Namespace);
Console.WriteLine(typeof(Sharing.Stock.Line).Namespace);
EOF
build Sharing

step "A project that lists its files itself, in the project or in Directory.Build.targets"
# Reached through a symbolic link: the namespaces must be of the folders of the project, not of the machine.
cp -r "$work/Planner" "$work/Listed.real"
ln -s Listed.real "$work/Listed"
rm -rf "$work/Listed/bin" "$work/Listed/obj" "$work/Listed/migrations"
mv "$work/Listed/Planner.csproj" "$work/Listed/Listed.csproj"
replace "$work/Listed/Listed.csproj" '<PublishAot>true</PublishAot>' '<RootNamespace>Planner</RootNamespace>'
cp "$work/Listed/Listed.csproj" "$work/Listed.csproj.unlisted"
# It also declares a property that the package declares, which must not be in the way.
listed='<ItemGroup><CompilerVisibleProperty Include="RootNamespace" /><AdditionalFiles Include="schema/*.goql" /></ItemGroup>'
replace "$work/Listed/Listed.csproj" '</Project>' "$listed</Project>"

# The compiler drops a file that it is given twice without a word, so the build alone would prove nothing.
times_added() {
  (cd "$work" && dotnet msbuild "$work/$1" -nodeReuse:false -p:Configuration=Release -target:Compile -getItem:AdditionalFiles) |
    grep -c '"FullPath": ".*\.goql"'
}

build Listed
[[ $(times_added Listed) == 1 ]] || fail "a file listed in the project was added again"

# Only what the project lists, and the only file of the list is taken away: it must compile again, and fail.
build Listed -p:EnableDefaultGoodbItems=false
mv "$work/Listed/schema/app.goql" "$work/app.goql.away"
if build Listed -p:EnableDefaultGoodbItems=false >"$work/listed-removed.log"; then
  fail "the project did not compile again without the file it listed"
fi
grep -qE 'CS0234|CS0246' "$work/listed-removed.log" ||
  { cat "$work/listed-removed.log"; fail "the build failed for another reason"; }
mv "$work/app.goql.away" "$work/Listed/schema/app.goql"

cp "$work/Listed.csproj.unlisted" "$work/Listed/Listed.csproj"
cat >"$work/Listed/Directory.Build.targets" <<'EOF'
<Project>
  <ItemGroup>
    <AdditionalFiles Include="$(MSBuildProjectDirectory)/schema/app.goql" />
  </ItemGroup>
</Project>
EOF
build Listed --no-incremental
[[ $(times_added Listed) == 1 ]] || fail "a file listed in Directory.Build.targets was added again"

# Listed by its real path in the project opened through the link: the compiler is given two paths of one file, which
# the generator reads once, with the namespace of the file in the project (Program.cs uses it).
replace "$work/Listed/Directory.Build.targets" '$(MSBuildProjectDirectory)' "$work/Listed.real"
build Listed --no-incremental >"$work/second-path.log" ||
  { cat "$work/second-path.log"; fail "a file listed by its real path was read twice"; }
# The compiler has both paths: without that the build would prove nothing.
[[ $(times_added Listed) == 2 ]] || fail "the compiler was not given two paths of one file"
replace "$work/Listed/Directory.Build.targets" "$work/Listed.real" '$(MSBuildProjectDirectory)'

step "The files turned off"
# Listed by itself, in Directory.Build.targets, it builds.
build Listed --no-incremental -p:EnableDefaultGoodbItems=false
for property in EnableDefaultGoodbItems EnableDefaultItems; do
  # The application lists nothing: without the files there is nothing generated to compile against. With
  # EnableDefaultItems=false it has to list its sources, and lists no schema.
  # The odd expansion below is for bash 3.2, of macOS, which takes an empty array for an unset variable.
  extra=()
  if [[ $property == EnableDefaultItems ]]; then
    extra=(-p:CustomAfterMicrosoftCommonTargets="$work/compile.targets")
    echo '<Project><ItemGroup><Compile Include="Program.cs" /></ItemGroup></Project>' >"$work/compile.targets"
  fi
  if build Planner --no-incremental -p:$property=false ${extra[@]+"${extra[@]}"} >"$work/off.log"; then
    fail "$property=false did not turn the files off"
  fi
  grep -q 'CS0246' "$work/off.log" || { cat "$work/off.log"; fail "$property=false failed for another reason"; }
done

step "A schema in a class library, and the generator through it; names as written"
# The spatial companion, so that every reference between the packages is on the way to the generator.
project Ledger Library "$(package Goodb.Spatial.PostgreSql)"
cat >"$work/Ledger/schema/ledger.goql" <<'EOF'
module ledger;

entity Account {
  id: Int @primary;
  Owner: String;
}
EOF

# No package of its own: what it has of Goodb comes through the library.
project Books Exe '<ProjectReference Include="../Ledger/Ledger.csproj" />' \
  "<GoodbNamingConvention>verbatim</GoodbNamingConvention>"
cat >"$work/Books/schema/books.goql" <<'EOF'
module books;

entity Entry {
  id: Int @primary;
  Memo: String;
}
EOF
cat >"$work/Books/Program.cs" <<'EOF'
Console.WriteLine(typeof(Books.Schema.Books.Entry).Name + " " + typeof(Ledger.Schema.Ledger.Account).Name);
EOF

build Books
[[ $(dotnet "$work/Books/bin/Release/net10.0/Books.dll") == "Entry Account" ]] || fail "the library's schema is missing"
# The naming convention of the application reaches the generator for the application, not for the library, and one
# folder of migrations is of one convention.
if (cd "$work/Books" && "$work/tools/goodb" migration create --name init >"$work/books.log" 2>&1); then
  fail "the tool wrote one migration for two naming conventions"
fi
grep -q 'ORM234' "$work/books.log" || { cat "$work/books.log"; fail "the tool refused for another reason than ORM234"; }
replace "$work/Ledger/Ledger.csproj" '<Nullable>' '<GoodbNamingConvention>verbatim</GoodbNamingConvention><Nullable>'
(cd "$work/Books" && "$work/tools/goodb" migration create --name init)
(cd "$work/Books" && "$work/tools/goodb" migration script --provider postgres) >"$work/books.sql"
grep -q '"Memo"' "$work/books.sql" || fail "GoodbNamingConvention did not reach the tool"
grep -q '"Owner"' "$work/books.sql" || fail "the schema of the library is not in the migration"

step "A library that only has a schema: no engine, no driver, and one file left out"
project Domain Library "$(package Goodb.Abstractions)$(package Goodb.SourceGeneration)" \
  '<DefaultItemExcludes>$(DefaultItemExcludes);schema/draft.goql</DefaultItemExcludes>'
cp "$work/Ledger/schema/ledger.goql" "$work/Domain/schema/domain.goql"
echo 'this is not GoodbQL {' >"$work/Domain/schema/draft.goql"
echo 'public sealed class Uses { public Domain.Schema.Ledger.Account? Account { get; init; } }' >"$work/Domain/Uses.cs"
build Domain
if grep -qE '"(Goodb\.(Core|Provider\.[A-Za-z]+)|Npgsql|Microsoft\.Data\.Sqlite[A-Za-z.]*)/' "$work/Domain/obj/project.assets.json"; then
  fail "a library that only has a schema got the engine or a driver"
fi

# The application that uses it has the provider, and the generator comes to it by both ways.
project Shop Exe "$(package Goodb.Provider.Sqlite)<ProjectReference Include=\"../Domain/Domain.csproj\" />"
cat >"$work/Shop/schema/shop.goql" <<'EOF'
module shop;

entity Order {
  id: Int @primary;
}
EOF
echo 'Console.WriteLine(typeof(Shop.Schema.Shop.Order).Name + " " + typeof(Domain.Schema.Ledger.Account).Name);' \
  >"$work/Shop/Program.cs"
build Shop
[[ $(dotnet "$work/Shop/bin/Release/net10.0/Shop.dll") == "Order Account" ]] ||
  fail "the application does not have the schema of the library"

step "The migration engine by itself, published with Native AOT"
# It has no public type: the whole of it, and of the language, is kept, so that the publish looks at all of it.
roots='<TrimmerRootAssembly Include="Goodb.Migrations" /><TrimmerRootAssembly Include="Goodb.Language" />'
project Migrator Exe "$(package Goodb.Migrations)$roots" "<PublishAot>true</PublishAot>"
echo 'Console.WriteLine("kept");' >"$work/Migrator/Program.cs"
build Migrator
(cd "$work/Migrator" && dotnet publish -c Release -r "$rid" -o "$work/aot-migrator" -nodeReuse:false) | tee "$work/publish-migrator.log"
if grep -E 'warning [A-Z]+[0-9]+' "$work/publish-migrator.log"; then
  fail "the publish of the migration engine has warnings"
fi
[[ $("$work/aot-migrator/Migrator") == "kept" ]] || fail "the native program that has the engine did not run"

step "Migrations that the project does not list"
project Moving Library "$(package Goodb.Abstractions)$(package Goodb.SourceGeneration)"
cp "$work/Ledger/schema/ledger.goql" "$work/Moving/schema/moving.goql"
mkdir -p "$work/Moving/migrations"
printf 'module ledger;\n' >"$work/Moving/migrations/0001_init.goml"

# fails_with <code> [<arguments>]: the build of Moving fails and says that.
fails_with() {
  if build Moving "${@:2}" >"$work/moving.log"; then
    fail "the migrations were not reported: $1"
  fi
  grep -q "error $1" "$work/moving.log" || { cat "$work/moving.log"; fail "the build failed for another reason than $1"; }
}

fails_with ORM234
# hash <file>: as the lock writes it, for a file with LF and no byte order mark.
hash() {
  if command -v sha256sum >/dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -d' ' -f1
}
lock=$work/Moving/migrations/migrations.lock
printf 'goodb-migrations 1 naming=snake_case\ninit sha256:%s 1\n' "$(hash "$work/Moving/migrations/0001_init.goml")" >"$lock"
# A warning would fail the build: the hash has to be the same.
build Moving

# Both files listed as well, by relative paths: neither is added a second time.
listed='<ItemGroup><AdditionalFiles Include="migrations/*.goml;migrations/migrations.lock" /></ItemGroup>'
cp "$work/Moving/Moving.csproj" "$work/Moving.csproj.unlisted"
replace "$work/Moving/Moving.csproj" '</Project>' "$listed</Project>"
build Moving --no-incremental
added=$( (cd "$work/Moving" && dotnet msbuild -nodeReuse:false -p:Configuration=Release -target:Compile -getItem:AdditionalFiles) |
  grep -cE '"FullPath": ".*(\.goml|migrations\.lock)"')
[[ $added == 2 ]] || fail "the migrations were added $added times"
cp "$work/Moving.csproj.unlisted" "$work/Moving/Moving.csproj"
build Moving

# Incremental on purpose: a lock that is taken away, or a file that arrives, compiles the project again.
mv "$lock" "$work/lock.away"
fails_with ORM234
mv "$work/lock.away" "$lock"
build Moving
printf 'module ledger;\n' >"$work/Moving/migrations/0003_later.goml"
fails_with ORM232
build Moving -p:GoodbMigrationChecks=false --no-incremental

step "A file that is taken away"
rm "$work/Books/schema/books.goql"
# Incremental on purpose: the compilation must not be taken for up to date.
if build Books >"$work/removed.log"; then
  fail "the project did not compile again without the file"
fi
grep -qE 'CS0234|CS0246' "$work/removed.log" || { cat "$work/removed.log"; fail "the build failed for another reason"; }

if [[ -n $destination ]]; then
  step "The packages of a release"
  for package in "${published[@]}"; do
    cp "$feed/$package.$version.nupkg" "$destination/" || fail "$package is missing"
    # The generator has its symbols inside its assembly, and the language server has none.
    [[ $package == Goodb.SourceGeneration || $package == Goodb.LanguageServer ]] ||
      cp "$feed/$package.$version.snupkg" "$destination/" ||
      fail "the symbols of $package are missing"
  done
  ls "$destination"
fi

printf '\nThe packages work (%s, %s).\n' "$version" "$rid"
