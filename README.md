# Fuck This JIT

Records which methods EFT's Unity Mono JIT compiles after the first main menu and compiles them ahead of time in small slices while you are in the menu or hideout, so raids stall less on first-use JIT compiles (SPT 4.1 mod).

## How it works

- **Recording.** A native Mono profiler (`FuckThisJIT.Native.dll`) notes every method the JIT compiles after the first main menu, including during raids. Methods compiled on the main thread during a raid are the ones that cost a frame, so they come first in the prewarm order.
- **Cache.** The learned methods are stored by assembly name, module version and metadata token (plus generic arguments), so entries from an older game or mod build are dropped automatically when they no longer resolve.
- **Prewarming.** On every later launch the recorded methods are compiled on the main thread, a few milliseconds per frame, while you are in the menu, stash, traders or hideout. It pauses when raid loading starts and continues from the same place back in the menu. A pass runs once per launch.
- **Counter.** `FuckThisJIT done/total` is shown top left while a pass runs. It is never shown in a raid.
- A method whose compile throws is quarantined (kept in the cache, never tried again). Harmony-patched methods are left alone.

The first launch after installing has nothing to prewarm; it only learns. The benefit starts with the second launch and grows as more raids are recorded.

## Settings

In the BepInEx configuration manager (`BepInEx/config/com.rootdarkarchon.fuckthisjit.cfg`):

| Section / key | Default | Meaning |
|---|---|---|
| `General` / `Enabled` | on | Prewarm recorded methods in the menu. |
| `General` / `Record` | on | Learn which methods the JIT compiles. |
| `General` / `FrameBudgetMs` | 8 | Main-thread milliseconds per frame for recording and prewarming together (0.5 to 16). |
| `General` / `ShowCounter` | on | Show the progress counter. |
| `Debug` / `Logging` | off | Extra diagnostics, including a per-pass summary (compiled, skipped, evicted, quarantined, milliseconds). |

To reset what was learned, delete `BepInEx/config/FuckThisJIT/cache/methods.tsv` while the game is closed.

## Fika

Client-local; works with Fika. The mod does not use the network and needs nothing from the Fika server. It also runs on a Fika headless client and is meant to benefit it: the headless host shows the same menu and raid lifecycle hooks (`LocalGameMatching`, `OnApplicationLoaded`), so it records and prewarms there too. The counter is never drawn on headless (batch mode or the `com.fika.headless` plugin). Fika headless runs the menu at 1 fps, so one prewarm slice per second makes a pass slow there. Headless behaviour is derived from the Fika-Headless source and not yet observed in a run. Details: [docs/research/lifecycle-hooks.md](docs/research/lifecycle-hooks.md).

## Data locations

- Shipped files: `BepInEx/plugins/FuckThisJIT/` (never written to at runtime): `FuckThisJIT.dll`, `FuckThisJIT.Native.dll`.
- Settings: `BepInEx/config/com.rootdarkarchon.fuckthisjit.cfg`.
- Mutable data (cache, state, captures, benchmarks, dumps, logs): `BepInEx/config/FuckThisJIT/<kind>/`, created on first use and never pruned. This mod writes only `BepInEx/config/FuckThisJIT/cache/methods.tsv` (the method cache; a text file, written atomically via `methods.tsv.tmp`).

## Build

The SPT install is read from the `TARKOV_SPT_INSTALL` environment variable; override it with `-p:SptInstallPath=...` (dotnet) or `-SptInstallPath` (Build.ps1).

```powershell
dotnet build FuckThisJIT.slnx -c Release
dotnet test tests/FuckThisJIT.Tests -c Release
```

## Package

Builds, stages the payload, zips it to `artifacts/release/` and writes a `.receipt.json` next to the zip. Nothing is installed.

```powershell
.\scripts\Build.ps1
```

## Install

Refuses while EscapeFromTarkov (or the SPT server from the same install) is running. Files are plainly overwritten (nothing is deleted or backed up). The install receipt goes to `artifacts/install-receipt.json`.

```powershell
.\scripts\Build.ps1 -Install
# or an explicit install:
.\scripts\Build.ps1 -Install -SptInstallPath $env:TARKOV_SPT_INSTALL
```

## License

MIT, see [LICENSE](LICENSE).
