---
name: run-livetests
description: Run Multiplayer Compatibility's live-test suites (a host and a client RimWorld 1.7 game joined through Multiplayer) against the right Multiplayer build, preferring the developer's local Multiplayer checkout. Use when asked to run, rerun or verify a live-test suite ("run the common-sense suite", "live-test this fix", "check it against my Multiplayer"), or to confirm in the game that a compat change works.
---

# Run the live tests against the right Multiplayer

The runner carries a Multiplayer build: the one `LiveTests/livetests.json` pins, the fork's `integration-latest`
release. In a development environment, prefer the developer's own Multiplayer checkout. A compat fix is often tested
together with a Multiplayer change that is not released yet, and a run against the release then tests the wrong thing.

`LiveTests/README.md` has the commands and options; this skill adds which Multiplayer to use and when to build it.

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

The test mod compiles against Multiplayer's internals, so the local Multiplayer goes into both the runner's build and
the run. With a local `dotnet`, build compat, then follow the README's "To test against a Multiplayer you patched
locally":

```sh
dotnet msbuild LiveTests/livetests.proj -t:Build -p:LiveTestsMods=<checkout>
dotnet artifacts/livetests/runner/multiplayer-compat-livetests.dll --suite <suite> --mod "$PWD" \
  --mod <checkout> --test-mod artifacts/livetests/testmod
```

Without a local `dotnet`, build in a .NET SDK container instead, and run the native runner it writes for this machine.
`Bundle` copies every file of each folder it embeds, so give it packaged mods, not the checkout with its `.git` and
`Source`: compat as `release-integration.yml` packages it (`About`, `Assemblies`, `Referenced`, `Languages`), and
Multiplayer as the checkout's own release workflow packages it. The folders are separated by `;`, quoted for the
command line: a `,` there separates properties (MSB1006).

```sh
dotnet msbuild LiveTests/livetests.proj -t:Bundle '-p:LiveTestsMods="<packaged compat>;<packaged Multiplayer>"' \
  -p:LiveTestsStamp=local -p:LiveTestsOutput=<folder>
```

`Bundle` writes a self-contained runner for Windows (`…-windows.exe`) and for both kinds of Mac (`…-macos-*.zip`, a zip
only to keep the executable bit). Run it with `--suite <suite>`; its bundle already holds compat and Multiplayer.

With the pinned release, leave the local Multiplayer out of `LiveTestsMods` and drop `--mod <checkout>`.

## 4. Report which Multiplayer was used

The report's `sources` line only says `--mod folder` for a local Multiplayer. Next to the result, give the checkout's
path, branch, commit and whether it had uncommitted changes, or say that the run used the pinned release.
