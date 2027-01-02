---
name: run-livetests
description: Run Multiplayer Compatibility's live-test suites (a host and a client RimWorld 1.7 game joined through Multiplayer) against the right Multiplayer build, preferring the developer's local Multiplayer checkout. Use when asked to run, rerun or verify a live-test suite ("run the common-sense suite", "live-test this fix", "check it against my Multiplayer"), or to confirm in the game that a compat change works.
---

# Run the live tests against the right Multiplayer

Without another choice, a build uses the Multiplayer that `LiveTests/livetests.json` pins: the fork's
`integration-latest` release. In a development environment, prefer the developer's own Multiplayer checkout. A compat
fix is often tested together with a Multiplayer change that is not released yet, and a run against the release then
tests the wrong thing.

`LiveTests/README.md` has the commands and options; this skill adds which Multiplayer to use and when to build it.

**Don't change `LiveTests/COMPAT-COVERAGE.md` in the pull request of a suite or a fix.** It is a snapshot of the last run
of all suites, and changes only with a full run for a release. The ongoing coverage is in the Multica document "Live-test
coverage: Multiplayer-Compatibility".

## 1. Choose the Multiplayer

- **Find the checkout.** You may already know where it is, from memory, project notes or a folder next to this repo
  whose `About/About.xml` has the package ID `rwmt.multiplayer`. If you do not, ask the user for the path; do not
  search the whole disk.
- **Ask which Multiplayer the run should test**, unless the task already says:
  - the checkout as it is: its current branch, with any uncommitted changes;
  - another branch or pull request: check it out in a scratch `git worktree` of the checkout, and never switch the
    branch of the user's own working tree;
  - the pinned release: no local Multiplayer at all.

## 2. Build it only when it is out of date

The checkout's build is `1.7/AssembliesCustom/Multiplayer.dll`. It is current when it is newer than the checkout's
last commit (`git log -1 --format=%ct`) and than every uncommitted change under `Source/` (`git status --porcelain
Source`). Otherwise build it the way that checkout's own notes and skills say. Do not rebuild a current build.

## 3. Build the runner and run

The test mod compiles against Multiplayer's internals, so a run has to load the same Multiplayer that the build used.
The target `Dev` sees to that: it builds compat, the runner and the test mod, and puts them into
`artifacts/livetests/dev` together with a copy of that Multiplayer. `<system>` is the computer that runs the games:
`win-x64`, `osx-arm64` (a Mac with Apple silicon) or `osx-x64` (a Mac with Intel).

```sh
docker run --rm -v "$PWD:/src" -w /src -v "<checkout>:/mp:ro" -v rimworld-nuget:/root/.nuget/packages \
  -v rimworld-livetests-cache:/root/.cache/rimworld-livetests mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet msbuild LiveTests/livetests.proj -t:Dev -p:LiveTestsRuntime=<system> -p:LiveTestsMods=/mp
```

In PowerShell write it on one line, with `"${PWD}:/src"`. With a local `dotnet`, the last line alone does the same, with
`-p:LiveTestsMods=<checkout>`. The checkout can be a whole one or a packaged folder: only what the game loads is copied,
so not its `.git`, `Source` or other builds.

Then start it with all three folders of that build:

```sh
D=artifacts/livetests/dev
$D/runner/multiplayer-compat-livetests --suite <suite> --test-mod $D/testmod \
  --mod $D/Multiplayer-Compatibility --mod $D/Multiplayer
```

The README has the same start for PowerShell. Don't build again while a run from this folder is going, as the games use
its files.

With the pinned release, leave out `LiveTestsMods` (and the `/mp` volume). The start stays the same: `dev/Multiplayer`
is then a copy of the release.

Build the bundle (`-t:Bundle`, see the README) only when somebody else will run it, or to test the package itself. It
takes longer, as it makes runners for all three systems.

## 4. Report which Multiplayer was used

For a checkout, the report's `sources` line only says `--mod folder`. Next to the result, give the checkout's path,
branch, commit and whether it had uncommitted changes. For the pinned release the line names the release and its
SHA-256: give those.

If the report warns that the test mod was compiled against another Multiplayer, the folders are not from the same build.
Don't use that result: start again with the three folders in `dev`.
