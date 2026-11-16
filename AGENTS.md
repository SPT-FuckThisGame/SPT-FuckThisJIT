# Agent guide: Fuck This JIT

Read `skill://tarkov-modding` before any work in this repo. It holds the shared Tarkov/SPT conventions: environment variables, identity rules, build and package flow, runtime behaviour. For investigation also read `skill://tarkov-investigate`. When delegating, name these skills in the subagent's task context: subagents don't receive this file. This file holds only rules specific to this project; where it conflicts with the skill, this file wins.

## Project rules

- **Main thread only.** Every compile (`RuntimeMethodHandle.GetFunctionPointer()`) runs on the Unity main thread: the Mono JIT runs static constructors of `beforefieldinit` types at compile time on the compiling thread. In EFT's mscorlib `RuntimeHelpers.PrepareMethod` is empty and compiles nothing. Never move prewarming to a worker thread.
- **Menu only.** Prewarming and draining native records happen only in the `Menu` phase (`JitSession`). The `Raid` phase runs from the `TarkovApplication.LocalGameMatching` prefix until the `TarkovApplication.OnApplicationLoaded` postfix. Recording is never armed before the first `OnApplicationLoaded`.
- **Own work is not recorded.** The recorder and prewarmer run under `ftj_set_thread_suppressed(1)` (reset in `finally`), so the mod's own resolving and compiling never enter the cache.
- **Cache entries are build-independent.** Keys carry assembly simple name, module MVID, method token and generic arguments, never obfuscated type names. An entry that no longer resolves (assembly missing, MVID differs, token or generic arguments invalid) is evicted and the eviction persisted. An entry whose compile throws is quarantined (kept, never retried).
- **Skipped, not evicted:** abstract, open-generic, P/Invoke, internal-call and runtime-implemented methods, and methods in `Harmony.GetAllPatchedMethods()` (snapshot at pass start).
- **Pure logic stays pure.** `KeyText`, `TypeKey`, `MethodKey`, `ReflectionKeys`, `MethodStore`, `MethodStoreFile`, `TimeSlice` have no game or Unity dependency and are linked into `tests/FuckThisJIT.Tests`. Do not add game references to them.
- **IMGUI overlay:** `CounterOverlay` derives visibility, text and rect on the Layout event only and reuses them for the other event types, so the shown height cannot change within a frame.
- Verified hook symbols and their EFT build are in `docs/research/lifecycle-hooks.md`; re-verify them after an EFT update.
- The native DLL source is in `native/`; the managed side only P/Invokes the ABI. Changing an exported signature means bumping `FTJ_ABI_VERSION` and `Native.ExpectedAbiVersion` together.

## Persisted contracts

Never rename these once released.

- **Config file** `BepInEx/config/com.rootdarkarchon.fuckthisjit.cfg`, defined in `src/FuckThisJIT/Settings.cs`:
  - `[General]` `Enabled` (bool, default true: prewarm), `Record` (bool, true: learning), `FrameBudgetMs` (float 0.5 to 16, default 8), `ShowCounter` (bool, true).
  - `[Debug]` `Logging` (bool, false), `LoggingHotkey` (`KeyboardShortcut`, unbound).
- **Method cache** `BepInEx/config/FuckThisJIT/cache/methods.tsv`, format version 1, defined in `MethodStore.cs` / `MethodStoreFile.cs`: UTF-8 without BOM, LF. Line 1 `#ftj-methods<TAB>1`, then `#` comment lines, then one entry per line `key<TAB>tier<TAB>sequence<TAB>quarantined` (tier 0 = compiled on the main thread during a raid, 1 = anything else; sequence = first-seen order; quarantined 0/1). A different version number makes the load throw: the plugin logs one error, the feature stays off and the file is left untouched. Written atomically through `methods.tsv.tmp` + replace. Any change to the line format, the key grammar or the tier meaning needs a new `FormatVersion`.
- **Key grammar** (`KeyText.cs`, `TypeKey.cs`, `MethodKey.cs`): method `asm ';' mvid32 ';' token8 ['<' types '>'] ['!<' types '>']`; type `'(' asm ';' mvid32 ';' token8 ['<' types '>'] ')'` followed by `[]`, `[rank]`, `&` or `*` suffixes; `asm` percent-escaped to `[A-Za-z0-9._-]`; `System.__Canon` arguments are written as `System.Object`.
- **Native ABI** version 1 (`native/include/ftj_api.h`, `Native.ExpectedAbiVersion`): library `BepInEx/plugins/FuckThisJIT/FuckThisJIT.Native.dll`, loaded by full path under `ModPaths.PluginDir` before any DllImport by name `FuckThisJIT.Native`.
- **Identity:** plugin GUID `com.rootdarkarchon.fuckthisjit`, Harmony id the same, install folder `FuckThisJIT`.
- **Interop touch points:** Harmony patches on `EFT.TarkovApplication.LocalGameMatching(TimeAndWeatherSettings, bool)` (prefix, `Priority.First`) and `EFT.TarkovApplication.OnApplicationLoaded()` (postfix); headless detection by plugin GUID `com.fika.headless` and `Application.isBatchMode`. No other mod is modified or required.
