# NuGet release-asset feed contract

Some Echelon libraries are released as NuGet packages that are **not on
nuget.org**. Their `.nupkg` files are GitHub release assets with build-provenance
(Sigstore) attestations, and the Registry records every asset's SHA-256:

- Ordo's `ordo-core.nupkg`;
- Arca's `EchelonFoundry.Arca.Core` and `EchelonFoundry.Arca.GitHub` until
  Arca's nuget.org Trusted Publishing exists (arca DF-ARCA-2026-0006).

Conditor installs such a release into a consuming repository through a **local
NuGet feed**, and refuses every state it cannot prove. Implementation:
`src/Conditor.Core/NugetFeed.fs` and `NugetConfiguration.fs`. Specification by
test: `tests/Conditor.Tests/NugetFeedTests.fs` `NugetSourcesTests.fs` and
`NugetSourceSafetyTests.fs`.

Before this contract, a consumer vendored such a package by hand. Praxis, for
example, keeps `vendor/nuget/echelonfoundry.ordo.core.1.5.0.nupkg`, an
`ordo-core.lock` and a `NuGet.config` mapping. Conditor now does the same thing
generally, from the Registry.

## Which releases

A component of the repository's Registry authority (its resolved release set)
qualifies when it is a `project-binding` with:

- distribution class `nuget-library`;
- distribution mechanism `github-release`;
- lifecycle state `active`;
- a release manifest SHA-256;
- one or more artifacts with purpose `package`, each named
  `<PackageId>.<version>.nupkg` with a 64-character SHA-256 and a distinct
  package id.

Each package is downloaded from
`https://github.com/<repository>/releases/download/<tag>/<artifact>`. A
component that is not a feed release is unaffected. A component that has an
embedded Conditor descriptor (Aegis, on nuget.org) keeps its descriptor's
binding.

## What a repository holds

| Path | Content |
|---|---|
| `vendor/nuget/<PackageId>.<version>.nupkg` | The unmodified release asset, whose SHA-256 equals the Registry's |
| `vendor/nuget/<system>.lock` | `conditor.nuget-feed-lock/v1`: system, version, repository, tag, release-manifest digest, and per package its id, version, asset, digest and URL |
| `NuGet.config` | Package source `echelon-vendor` = `vendor/nuget`, and `packageSourceMapping` that maps each package id to `echelon-vendor` and to no other source |

An existing file is edited in place whatever its letter case: `dotnet new
nugetconfig` names it `nuget.config`, and on Linux .NET reads that file before
`NuGet.config`.

### Your other package sources keep working

With a mapping, .NET searches only the sources the mapping names. So Conditor
also maps every source that was in use. It reads the same files as .NET: the
repository's, those of parent directories, the user's and the machine's. A
disabled source, or one that a `<clear/>` drops, is not in use.

| Before | What Conditor adds to the repository's file, besides its feed |
|---|---|
| No mapping anywhere | Each source in use, mapped to `*`: searched for every package, as before |
| A mapping in the repository's file | Nothing. Your mapping is not changed |
| A mapping only in an inherited file | A copy of its source names and patterns, with `nuget.org` added when no source here has that name |

On a machine that has only `nuget.org`, such as a build server, a copied
mapping still serves every package that matches no other pattern: `nuget.org`
serves `*` there, and the patterns of a source here that is the nuget.org feed
under another name. **Packages that match a copied pattern need its source on
every machine.** With `corp` mapped to `Microsoft.*`, for example, public
`Microsoft` packages do not restore where `corp` is missing. The plan and the
command print these patterns with a warning; Conditor does not widen them. Conditor refuses to copy a
mapping that keeps an enabled `nuget.org` from serving every package, or that
leaves out a source the repository's file declares: it would break other
machines, and widening it would undo your choice. Write a mapping that fits
everyone into the repository's own file instead.

**Inherited sources are written by name only.** `NuGet.config` is committed, so
a source from your user or machine configuration appears in it as
`<packageSource key="its name">`. The name is needed because .NET would stop
searching that source without it. Its address and its
`packageSourceCredentials` are never copied or printed. On a machine without
that source the name does nothing. `conditor plan`, `init`, `upgrade`,
`upgrade --current` and `repair` print the names. In `upgrade --current` they
are part of the plan digest. Check them before you commit the file. If you do
not want a name there, rename the source, or disable it before you run
Conditor.

An inherited name that can hold a credential is refused, and never printed: an
address (`://`), or a `:` before an `@`. A name such as `team-feed@Release` is
fine. A name of that kind already in the repository's own file is mapped, but
still not printed. A name that is empty or starts or ends with white space is
refused wherever it is, because no mapping can match it. Rename such a source.
Once the repository has its mapping, an inherited name like these no longer
stops Conditor; `conditor doctor` warns.

`nuget.org` is mapped too, unless the repository's file drops inherited sources
with `<clear/>` or disables `nuget.org`: other machines normally inherit it.
Conditor declares the `nuget.org` source itself only when no other source is in
use, so it does not replace a mirror with that name.

To look up private packages only in their own source, replace its `*` with their
id prefix, such as `Company.*`. Conditor keeps that.

**A new source needs a mapping.** After the feed exists, .NET does not search a
source you add later, or one that only a colleague's machine has, until it is
mapped. When the mapping still has the form Conditor writes (every source maps
`*`), `conditor upgrade` maps such sources. `conditor doctor` warns about
inherited ones; `conditor verify` does not fail for them, because they differ
between machines. Mapping a source to `*` widens where .NET looks: it then asks
that source for every package except the feed's own. To keep a restriction, do
not run `conditor upgrade`: list the source under `disabledPackageSources`, or
map it to its own ids only.

**Repositories set up by an earlier release.** Conditor used to map everything
else to `nuget.org` alone. `conditor verify` reports each source in the
repository's file that is left out. `conditor init`, `conditor upgrade` and
`conditor upgrade --current` map it. To keep a source unused, disable it. When
Conditor adds its feed to a mapping you wrote that sends everything to
`nuget.org`, it leaves a comment there, so that it never takes that mapping for
its own. Keep the comment.

Conditor follows .NET when one file declares a key twice, and when the target
is a symbolic link: it reads the parents of the folder the link leads to.

Not covered: sources set in project files (`RestoreSources`,
`RestoreAdditionalProjectSources`) or on the command line, and configuration
files in subdirectories. Map those yourself.

### What is refused

The feed's packages must come only from the feed. The mapping names each id
exactly, and .NET prefers an exact id to any prefix or `*`. **Only the package
ids listed in the feed's lock are pinned.** Any other package, one whose name
starts with `EchelonFoundry.` included, is looked up in every source that serves
`*`. Conditor refuses,
rather than overrides, these cases, and names the file. `conditor verify`
reports those marked with *:

- an `echelon-vendor` key that points elsewhere*, or that is inherited while
  the repository's file has none;
- `echelon-vendor` disabled in any file .NET reads*;
- a package id that another source already maps, in any file .NET reads*;
- an inherited file that is not valid XML or cannot be read*;
- an inherited mapping that must not be copied, and a source name that must not
  be written (both above);
- two configuration files whose names differ only in letter case, because .NET
  reads only one: merge them into `nuget.config` and delete the other*;
- a spelling .NET does not read on this system, such as `Nuget.Config` on Linux*.

**A repository inside another one.** A Git worktree in a folder of a repository
that has a feed inherits that repository's file. When the worktree's branch has
its own committed `NuGet.config`, Conditor works as usual; repair an old file in
the main checkout, because the worktree does not report it. When the branch has
none, `init` is refused, because the worktree's `echelon-vendor` would hide the
outer one. Move the worktree out of the folder, or start the `packageSources` of
its own file with `<clear />` and `nuget.org`, as the message shows.

`conditor init`, `conditor upgrade` and `conditor upgrade --current` (with
`--check` too) report every refusal while planning, before any tool is upgraded
or file is written.

The consumer references the packages by exact version, as with any NuGet
package.

## Operations

- **`conditor init`** (and `upgrade`) for a declared feed component plans
  `nuget feed <system>@<version>` and then verifies the feed.
- **`conditor verify`** (and `doctor`) proves the feed:
  - the lock is exactly this release's;
  - every package file holds the Registry's bytes;
  - `NuGet.config` maps every id to the feed only, and leaves out none of the
    sources it declares.
- **`conditor upgrade`** sets up the feed again, at the version it has, when an
  earlier mapping leaves out a source in use.
- **`conditor upgrade --current`**:
  - **Opt-in.** Declare the component in `conditor.json` at exactly the version
    the target set selects, then run `upgrade --current`. The plan lists it
    under `NuGet release-asset feeds` as `opt in at <version>`.
  - **Version change.** When the target set selects a newer version, the
    transition mode is `nuget-feed`. The previous version's package files are
    removed. Every exact pin of the package ids at the previous version moves
    to the new one: `PackageVersion` or `PackageReference` versions, however
    they are written (`docs/nuget-binding-upgrade.md`), in `*.props`, `*.targets`, `*.fsproj` and `*.csproj` outside `bin`, `obj`,
    `vendor`, `.git`, `.conditor` and `node_modules`. A pin at any other
    version or range is refused.
  - **Repair.** When the mapping an earlier release wrote leaves out a source
    of the repository's file, the plan sets the feed up again at the version it
    has. The packages in `vendor/nuget` are used when they still match the
    Registry digest.
  - **Digest.** The feed changes are part of the plan digest.

In every operation, every package is fetched and proven against the Registry
digest **before anything is written**. A mismatch changes nothing. After
writing, the feed is verified. When `init`, `repair` or plain `upgrade` fails
after that, for whatever reason, `NuGet.config` and `vendor/nuget` are put back
as they were, and the message says so. `upgrade --current` does not put them
back, because the exact pins it moved belong to the new version. A vendored
package that is replaced because its bytes did not match the Registry digest is
named in the output. `upgrade --current` then verifies the whole
repository against the staged authority before it commits the authority, the
manifest and the lock.

## Fetching

Packages are fetched in this order:

1. `upgrade --current` uses the package already in `vendor/nuget` when it has
   the Registry digest, then its `--artifact-mirror` directory, and honours
   `--offline`.
2. `init`, `upgrade` and `repair` also use the package already in
   `vendor/nuget` first, then the directory named by the environment
   variable `CONDITOR_ARTIFACT_MIRROR`, when it holds the asset.
3. Otherwise the release asset URL.

The Registry digest binds the bytes whatever their source. The Registry's own
release record is made only after the release's attestations have been
verified, so the digest also carries that provenance.
