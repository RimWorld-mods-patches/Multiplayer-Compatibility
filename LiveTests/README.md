# Multiplayer Compatibility live tests

Multiplayer Compatibility's suites for the [RimWorld live-test harness](https://github.com/RimOPS/rimworld-livetests).
Each suite runs compat against one mod in two native RimWorld 1.7 games, a host and a client joined through
Multiplayer: it checks that compat initializes for the mod on both peers and logs no error while patching it, and
its own cases press the mod's buttons, call its methods or use its designators on one peer and compare what the
named things save on both. A sync patch that is missing changes only the presser's game, and the case fails.
A case checks outcomes, not implementation details: what both games end up with (a pawn's position, a thing's saved
fields, its designations, a map's settings), compared on both peers after a wait that polls for it. Don't assert
which method ran, which job started or how long a step took: those break when the mod or the game reaches the same
state another way, and they pass when the state still differs.
A case that waits for something in the running game and then stops the game does both in one request:
`RunAndStopAsync`. Don't poll for the condition and send a separate pause after it: with slow requests, what the case
waited for can be over by then. For example, `await RunAndStopAsync("vehicle at", new JsonObject { ["x"] = 126 });` stops
a vehicle on its way. A suite adds its own conditions to `ExactConditions` in the test mod.

Which pause a new case uses:

- **The exact pause**, as `RunAndStopAsync` does by itself: both games stop themselves at the same tick, after at most 14
  ticks more at Ultrafast. Name Superfast (5 ticks) or Normal (none) when the case can't have these, with the reason.
  Give a wait that can take more than 10,000 ticks a larger `within`.
- **The ordinary pause**, which goes through the server as a player's does, for a case about pausing, joining, async time
  or time votes: run the whole case in `WithOrdinaryPauseAsync`.

The harness's README has the rules for the conditions under `RunUntilExactAsync`. The suites that still pause with a
separate request change with their next update.

A report lists the two setup cases as `<prefix>-join` and `<prefix>-compat`, such as `MT-join`, then the mod's own
cases by the IDs their ticket gives them, from `MT01`.
[COMPAT-COVERAGE.md](COMPAT-COVERAGE.md) is a snapshot of the last run of all suites: it ranks the patched mods by
popularity and lists the suites and what they found. A new suite doesn't change it.

| Path | What it is |
|---|---|
| `Runner/` | The suites: `CompatSuite.cs` (their base), `ModSuites.cs`, `VanillaExpanded*.cs`, registered in `CompatSuites.cs` |
| `livetests.proj` | The harness pin (repository, version, commit) and this repo's settings |
| `livetests-wrapper.targets` | The harness's wrapper, copied unchanged |
| `livetests.json` | The dependency manifest: compat is this repo's own mod, and Multiplayer floats on its `integration-latest` release |

## Running it

The runner (`multiplayer-compat-livetests`) carries compat, the pinned Multiplayer build and the test mod built
against it. A suite's other mods come from the game's Mods or Workshop folder, skipping copies made for another game
version, or from `--mod <dir>`, which needs neither Steam nor a subscription.

```sh
multiplayer-compat-livetests --help
multiplayer-compat-livetests --suite common-sense
multiplayer-compat-livetests --suite hugslib --mod <HugsLib 1.7 port>
```

Some cases change a field while its gizmo or window draws, where compat watches it, in a real OnGUI event. RimWorld
1.7 draws nothing for a covered or minimized game window, or while the session is locked or the display is off. So
those cases, and the ones that use a mod's settings window, need both windows visible, the session unlocked and the
display on; otherwise they are **BLOCKED**, the cases after them are not run, and the runner exits with 4. The message
names the game that drew nothing. A case for a DLC-only feature is BLOCKED on a game without that DLC, and the run can
still pass.

With `--headless` the games have no windows at all, for a computer without a monitor. It is not faster and uses more
CPU time. Cases that only work while a game draws, marked with `NeedsWindow = true` on their `ModCase`, are BLOCKED and
the others still run. Mark every new case that uses `GuiGizmo`, `GuiWindow`, a `GuiTab…Async` method, `DrawnAsync` or
`UseSettingsAsync`, whose own test-mod action waits for a draw, whose mod opens a window or reads a key while it draws,
that depends on what the camera shows or on the colonist bar (a headless game's screen has no size, and laying out the
bar never ends), or that uses what such a case set up.
Headless games also answer faster than drawn ones, and start at an earlier tick: when the host sets something up and the
client uses it, wait until both peers have it.

**Building it.** For a pull request, add the `live-tests` label: `pr-livetests.yml` attaches the downloads as
workflow artifacts. While you work on a suite or a patch, build only what your own computer needs. Name its system:
`win-x64`, `osx-arm64` (a Mac with Apple silicon) or `osx-x64` (a Mac with Intel).

With Docker, in the repository's folder. The two volumes keep the downloads for the next build:

```sh
docker run --rm -v "$PWD:/src" -w /src -v rimworld-nuget:/root/.nuget/packages \
  -v rimworld-livetests-cache:/root/.cache/rimworld-livetests mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet msbuild LiveTests/livetests.proj -t:Dev -p:LiveTestsRuntime=osx-arm64
```

In PowerShell write it on one line, with `"${PWD}:/src"`. With the .NET SDK installed, the last line alone does the same.

It builds compat, the runner and the test mod, and puts all that a run needs into `artifacts/livetests/dev`. The runner
brings its own .NET, so the computer that runs it needs none:

```sh
D=artifacts/livetests/dev
$D/runner/multiplayer-compat-livetests --suite common-sense --test-mod $D/testmod \
  --mod $D/Multiplayer-Compatibility --mod $D/Multiplayer
```

```powershell
$D = "artifacts/livetests/dev"
& "$D/runner/multiplayer-compat-livetests.exe" --suite common-sense --test-mod "$D/testmod" `
  --mod "$D/Multiplayer-Compatibility" --mod "$D/Multiplayer"
```

- **Always give all three folders of the same build.** `dev/Multiplayer` is a copy of the build that the test mod was
  compiled against. Without it the runner downloads the newest one, which can be another. With another one the run goes
  on, but the report starts with a warning.
- Each build deletes `dev` first, so after a failed build there is nothing to run.
- Don't build while a run from this folder is going: the games use its files.
- `-p:LiveTestsStamp=<name>` is the runner's version in the report, `dev` if you leave it out.

The build takes the current Multiplayer integration build and checks it against the SHA-256 GitHub reports for it. The
first build fetches the pinned harness commit into a per-user cache, which needs `git`. To test against a Multiplayer
you patched locally, give its folder, packaged or a whole checkout that is built: only what the game loads is copied.
The start stays the same, as `dev/Multiplayer` is then a copy of yours:

```sh
docker run --rm -v "$PWD:/src" -w /src -v "<your Multiplayer folder>:/mp:ro" -v rimworld-nuget:/root/.nuget/packages \
  -v rimworld-livetests-cache:/root/.cache/rimworld-livetests mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet msbuild LiveTests/livetests.proj -t:Dev -p:LiveTestsRuntime=osx-arm64 -p:LiveTestsMods=/mp
```

**The bundle** is for testers: one file for each system, with the mods inside. Build it to check the package itself, or
when somebody else will run it. It takes longer, as it makes trimmed programs for all three systems. From a packaged
compat folder (About, Assemblies, Referenced, Languages):

```sh
dotnet msbuild LiveTests/livetests.proj -t:Bundle -p:LiveTestsMods=<folder> -p:LiveTestsStamp=<version> \
  -p:LiveTestsOutput=<folder>
```

A bundle's report names the Multiplayer build inside. So does the report of a run from `dev` if the build downloaded
Multiplayer. For a folder of your own it says only "--mod folder".

A suite that runs with another Multiplayer than the test mod was compiled against still runs, but the runner warns on the
console and at the top of the report. Build again with that folder before you trust such a run.

To change the harness and these suites together, set `LiveTestsHarnessSource` to a harness checkout.
