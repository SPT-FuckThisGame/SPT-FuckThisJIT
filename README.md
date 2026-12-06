# Fuck This JIT

EFT stutters the first time it runs a piece of code, because the game compiles that code on the spot (Mono's JIT). This SPT 4.1 client mod remembers which code got compiled during your sessions and raids, and compiles it ahead of time while you sit in the menu, stash, traders or hideout. Fewer first-use hitches in raid, and it keeps learning as you play.

## Installation

Extract the release zip into your SPT folder (the one containing `EscapeFromTarkov.exe`), so you end up with `BepInEx/plugins/FuckThisJIT/FuckThisJIT.dll` and `FuckThisJIT.Native.dll`. Client only; nothing goes on the server. Optional on a Fika headless client (see [Fika](#fika)).

## What to expect

- **First launch: learning only.** There is nothing to prewarm yet. The mod just notes what the game compiles after the first main menu, including during raids.
- **From the second launch on: prewarming.** While you are in the menu, the recorded code is compiled a few milliseconds per frame. A counter `FuckThisJIT done/total` shows top left while it runs. Starting a raid pauses it; it picks up where it left off when you are back in the menu. It runs once per launch and is never active in a raid.
- **It gets better over time.** Every raid adds what was still missing. Code that caused a hitch on the main thread during a raid is prewarmed first.
- **Game and mod updates are handled.** Entries that no longer match the installed game or mod files are dropped automatically. Code that fails to compile is skipped from then on, and methods patched by other mods (Harmony) are left alone.

If you start a raid before a pass has finished, nothing breaks: the remaining code is simply compiled the normal way when the game needs it.

## How it works

- **Recording.** A small native Mono profiler (`FuckThisJIT.Native.dll`) notes every method the JIT compiles after the first main menu. Methods compiled on the main thread during a raid are the ones that cost a frame, so they come first in the prewarm order.
- **Cache.** The learned methods are stored by assembly name, module version and metadata token (plus generic arguments), so they survive restarts and stale entries are detected when a game or mod build changes.
- **Prewarming.** Compiles run on the main thread (Mono requires that for correctness) inside a per-frame time budget, only in the menu.

## Settings

In the BepInEx configuration manager (`BepInEx/config/com.rootdarkarchon.fuckthisjit.cfg`):

| Section / key | Default | Meaning |
|---|---|---|
| `General` / `Enabled` | on | Prewarm recorded methods in the menu. |
| `General` / `Record` | on | Learn which methods the JIT compiles. |
| `General` / `FrameBudgetMs` | 8 | Main-thread milliseconds per frame for recording and prewarming together (0.5 to 16). |
| `General` / `ShowCounter` | on | Show the progress counter. |
| `Debug` / `Logging` | off | Extra diagnostics, including a per-pass summary (compiled, skipped, evicted, quarantined, milliseconds). |
| `Debug` / `RaidReport` | off | Record every JIT compile during a raid (methods, generic instantiations, wrappers, dynamic methods, all threads) and write a report when you are back in the menu. Advanced setting; takes effect from the next raid. |

To reset what was learned, delete `BepInEx/config/FuckThisJIT/cache/methods.tsv` while the game is closed. The mod starts learning from scratch on the next launch.

### Raid JIT report

With `Debug` / `RaidReport` on, the native profiler also times every JIT compile from the start of raid loading until you are back in the menu (or the game quits), and the mod writes one folder per raid to `BepInEx/config/FuckThisJIT/captures/<yyyyMMdd-HHmmss>-raid/`:

- `summary.txt`: raid wall time and the loading, gameplay and ending durations, the prewarm state at raid start, compile counts and exclusive milliseconds per stage, main thread versus other threads and category (methods are split by whether they were in the cache), the 50 most expensive main-thread compiles in gameplay, and the 30 most expensive wrapper and dynamic-method names on the main thread.
- `compiles.tsv`: one row per compile with `start_ms`, `stage`, `thread`, `inclusive_us`, `exclusive_us`, `category`, `cache`, `token`, `name` (Mono full name) and `key`. Exclusive time leaves out compiles nested inside it on the same thread.

The folders are never pruned, and one log line with the totals is written when a report is done. The setting is off by default because every compile of a raid is kept, so the files can be large.

## Fika

Client-local; works with Fika. The mod does not use the network and needs nothing from the Fika server, so every player can decide for themselves whether to run it.

Optional on a Fika headless client: it records and prewarms there too, and the counter is never drawn. Headless runs the menu at 1 fps, so a prewarm pass is slow there, and headless behaviour is derived from the Fika-Headless source rather than observed in a run yet. Details: [docs/research/lifecycle-hooks.md](docs/research/lifecycle-hooks.md).

## Data locations

- Mod files: `BepInEx/plugins/FuckThisJIT/` (`FuckThisJIT.dll`, `FuckThisJIT.Native.dll`; never written to at runtime).
- Settings: `BepInEx/config/com.rootdarkarchon.fuckthisjit.cfg`.
- Learned methods: `BepInEx/config/FuckThisJIT/cache/methods.tsv` (plain text, kept across updates of the mod).
- Raid reports (only with `Debug` / `RaidReport` on): `BepInEx/config/FuckThisJIT/captures/<timestamp>-raid/`, one folder per raid, never pruned.

## Building from source

For developers; players only need the release zip. The SPT install is read from the `TARKOV_SPT_INSTALL` environment variable; override it with `-p:SptInstallPath=...` (dotnet) or `-SptInstallPath` (Build.ps1).

```powershell
dotnet build FuckThisJIT.slnx -c Release
dotnet test tests/FuckThisJIT.Tests -c Release
```

### Package

Builds, stages the payload, zips it to `artifacts/release/` and writes a `.receipt.json` next to the zip. Nothing is installed.

```powershell
.\scripts\Build.ps1
```

### Install from source

Refuses while EscapeFromTarkov (or the SPT server from the same install) is running. Files are plainly overwritten (nothing is deleted or backed up). The install receipt goes to `artifacts/install-receipt.json`.

```powershell
.\scripts\Build.ps1 -Install
# or an explicit install:
.\scripts\Build.ps1 -Install -SptInstallPath $env:TARKOV_SPT_INSTALL
```

## License

MIT, see [LICENSE](LICENSE).
