# Multiplayer Compatibility live tests

Multiplayer Compatibility's suites for the [RimWorld live-test harness](https://github.com/RimWorld-mods-patches/rimworld-livetests).
Each suite runs compat against one mod in two native RimWorld 1.7 games, a host and a client joined through
Multiplayer: it checks that compat initializes for the mod on both peers and logs no error while patching it, and
its own cases press the mod's buttons, call its methods or use its designators on one peer and compare what the
named things save on both. A sync patch that is missing changes only the presser's game, and the case fails.
A case checks outcomes, not implementation details: what both games end up with (a pawn's position, a thing's saved
fields, its designations, a map's settings), compared on both peers after a wait that polls for it. Don't assert
which method ran, which job started or how long a step took: those break when the mod or the game reaches the same
state another way, and they pass when the state still differs.
A case that waits for something in the running game and then stops the game does both in one request:
`RunUntilStoppedAsync` has the game pause itself as soon as the condition holds. Don't poll for the condition and send
a separate pause after it: with slow requests, what the case waited for can be over by then. For example,
`await RunUntilStoppedAsync("vehicle at", new JsonObject { ["x"] = 126 });` stops a vehicle on its way. A suite adds
its own conditions to `StopConditions` in the test mod.
A report lists the two setup cases as `<prefix>-join` and `<prefix>-compat`, such as `MT-join`, then the mod's own
cases by the IDs their ticket gives them, from `MT01`.
[COMPAT-COVERAGE.md](COMPAT-COVERAGE.md) ranks the patched mods by popularity and lists the suites and what they
found.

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
1.7 draws nothing for a covered or minimized game window, so those cases need both windows visible; otherwise they
are **BLOCKED**, the cases after them are not run, and the runner exits with 4. A case for a DLC-only feature is
BLOCKED on a game without that DLC, and the run can still pass.

With `--headless` the games have no windows at all, for a computer without a monitor. It is not faster and uses more
CPU time. Cases that only work while a game draws, marked with `NeedsWindow = true` on their `ModCase`, are BLOCKED and
the others still run. Mark every new case that uses `GuiGizmo`, `GuiWindow`, a `GuiTab…Async` method, `DrawnAsync` or
`UseSettingsAsync`, whose own test-mod action waits for a draw, whose mod opens a window or reads a key while it draws,
that depends on what the camera shows or on the colonist bar (a headless game's screen has no size, and laying out the
bar never ends), or that uses what such a case set up.
Headless games also answer faster than drawn ones, and start at an earlier tick: when the host sets something up and the
client uses it, wait until both peers have it.

**Building it.** For a pull request, add the `live-tests` label: `pr-livetests.yml` attaches the downloads as
workflow artifacts. Locally, build compat, then:

```sh
# a runner for your build of compat
dotnet msbuild LiveTests/livetests.proj -t:Build
dotnet artifacts/livetests/runner/multiplayer-compat-livetests.dll --suite common-sense --mod "$PWD" \
  --test-mod artifacts/livetests/testmod

# the downloads testers run, from a packaged compat folder (About, Assemblies, Referenced, Languages)
dotnet msbuild LiveTests/livetests.proj -t:Bundle -p:LiveTestsMods=<folder> -p:LiveTestsStamp=<version> \
  -p:LiveTestsOutput=<folder>
```

The first build fetches the pinned harness commit into a per-user cache, which needs `git`. Each build also takes the
current Multiplayer integration build, checks it against the SHA-256 GitHub reports for it, and compiles the test mod
against it; the report names the build a run used.

To test against a Multiplayer you patched locally, give its packaged folder when building, and the test mod compiles
against it and the bundle embeds it:

```sh
dotnet msbuild LiveTests/livetests.proj -t:Build -p:LiveTestsMods=<your Multiplayer folder>
dotnet artifacts/livetests/runner/multiplayer-compat-livetests.dll --suite common-sense --mod "$PWD" \
  --mod <your Multiplayer folder> --test-mod artifacts/livetests/testmod
```

To change the harness and these suites together, set `LiveTestsHarnessSource` to a harness checkout.
