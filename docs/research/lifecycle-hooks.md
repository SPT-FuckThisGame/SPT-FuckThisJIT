# Raid lifecycle hooks and handle resolution

Verified against EFT 0.16.9.40743 (`Assembly-CSharp` MVID `cc2d80b06d5b4cb1a5816d2cc901d4c7`, `mscorlib` MVID `8ce0bd04a7a04b4b9395538239d3fdd8`), SPT 4.1.6, on 2026-11-16 with the decompiler. Tags: `CONFIRMED` (read in the exact build or in the cited source), `[INFERENCE]` (follows from code that was read, not observed running), `UNVERIFIED`.

When EFT updates, re-resolve every symbol below with `compare_symbols` between the old and new `Assembly-CSharp` before touching `LifecyclePatches`.

## Phase model

| Phase | Starts | Ends |
|---|---|---|
| `Startup` | process start | first main menu (nothing is recorded or prewarmed) |
| `Menu` | `TarkovApplication.OnApplicationLoaded` (postfix) | `TarkovApplication.LocalGameMatching` (prefix) |
| `Raid` | `TarkovApplication.LocalGameMatching` (prefix) | next `OnApplicationLoaded` |

Phase changes call `ftj_set_phase`. Recording is armed (`ftj_set_recording(1)`, subject to the `Record` setting) by the first `OnApplicationLoaded` and is never armed earlier.

## Patched symbols (all `EFT.TarkovApplication`, type token `0x0200120F`)

| Method | Token | Patch | Meaning |
|---|---|---|---|
| `Task LocalGameMatching(TimeAndWeatherSettings timeAndWeather, bool inTransition = false)` | `0x060091F1` | prefix, `Priority.First`, never skips | Raid loading starts. CONFIRMED: `LocalGameMatching` shows the time-has-come screen, then `LoadMapAndData`, `GamePrepare`, `LocalGameCreate`. |
| `void OnApplicationLoaded()` | `0x060091EE` | postfix | Main menu shown. CONFIRMED: its only caller is the end of `TarkovApplication.MainMenu(Action)` (`CG_MainMenu.MoveNext`), after `MainMenuShowOperation.Execute` and `GamePrepare(isRaid: false)`. |

Why these two (CONFIRMED by caller search in the same build):

- `LocalGameMatching` callers: `OnReadyToStartMatchingAsync` (menu Ready button, offline/local raids), `Run` when `transitionStatus.InTransition` (transit raid to raid), `InternalStartGame`. Fika headless calls it directly (see below). `OnReadyToStartMatchingAsync` is therefore not a sufficient hook.
- `NetworkGameMatching` and `GameReconnect` serve online (non-local) raids; SPT forces `_raidSettings.Local` (`ForceRaidModeToLocalPatch`), so they are not used.
- `MainMenu(Action)` runs for the first menu (`PrepareGameJob` -> `PrepareData` -> `RunProfile` -> `Run` -> `MainMenu`) and for every return from a raid (`OnGameEnd` -> `ShowSessionResult` -> `ComebackToMainMenu` -> `PrepareGame` -> same chain). `Run` also reaches `MainMenu(delegate)` for the reconnect screen; `OnApplicationLoaded` still fires there, and `LocalGameMatching`/`GameReconnect` ends it.
- Transit: `OnGameEnd` with `ExitStatus.Transit` -> `ComebackToMainMenu` -> `PrepareGame` -> `Run` sees `transitionStatus.InTransition` -> `LocalGameMatching(inTransition: true)`; `MainMenu` is skipped, so the phase stays `Raid` across the transit. A second `LocalGameMatching` while already in `Raid` is ignored.
- Post-raid screens (session result) are before `ComebackToMainMenu`, so they are part of `Raid`.

### Interplay with other patches

- Fika 2.4.6 (source tag `v2.4.6`) patches `LocalGameMatching` with an `async void` prefix (`TarkovApplication_LocalGamePreparer_Patch`): it never skips the original. Our prefix runs at `Priority.First` so a skipping prefix from another mod cannot hide the raid start.
- `OnApplicationLoaded` is 25 IL bytes with a branch, above the Mono JIT inline limit [INFERENCE], and the patch is applied in `Awake`, before `CG_MainMenu.MoveNext` is first compiled. If a future build shrinks it, an inlined call would bypass the postfix. UNVERIFIED in game: look for the debug line `First main menu reached` with `Debug/Logging` on.

## Fika headless (Fika-Headless source tag `v1.5.3`)

Same hooks fire; differences:

- CONFIRMED: headless starts a raid by calling `tarkovApplication.LocalGameMatching(raidSettings.TimeAndWeatherSettings)` directly from `BeginFikaStartRaid` (`FikaHeadlessPlugin.cs`), bypassing `OnReadyToStartMatchingAsync`. The `LocalGameMatching` prefix covers it.
- CONFIRMED: headless does not replace `MainMenu`, `Run` or `OnApplicationLoaded`; it patches inner `MainMenuShowOperation` methods (`method_49/50/53`, `CG_method_77/78`, `CG_Init` transpiler) and adds `ConsoleScreen.OnProfileReceive`. The menu is shown through the same `MainMenu` flow, so `OnApplicationLoaded` is reached [INFERENCE: not run].
- CONFIRMED: `LocalGameCreate` is replaced by a skipping prefix (`Headless_LocalGameCreator_Patch`) and `ShowSessionResult` by `ComebackToMainMenu` (`TarkovApplication_ShowSessionResult_Patch`). Neither is patched by this mod, and the raid-end path still reaches `OnApplicationLoaded` via `ComebackToMainMenu` [INFERENCE].
- CONFIRMED: headless transit sets `transitionStatus` and re-enters through `Run` -> `LocalGameMatching(inTransition: true)`; the phase stays `Raid`.
- CONFIRMED: `FikaHeadlessPlugin.OnReady` sets `Application.targetFrameRate = 1` in the menu. A prewarm slice therefore runs about once per second on headless (`FrameBudgetMs` per frame), so a pass there is slow by construction.
- Detection (`JitSession.OnMenuReached`): `Application.isBatchMode` or plugin GUID `com.fika.headless` present in `Chainloader.PluginInfos` (all plugins are loaded by the first menu). The overlay is never drawn on headless; recording and prewarming run unchanged.

## Handle resolution (EFT `mscorlib`)

CONFIRMED in the exact build:

- `System.RuntimeMethodHandle` has `internal .ctor(IntPtr v)` (`0x06001AFA`); `System.RuntimeTypeHandle` has `internal .ctor(IntPtr val)` (`0x06001B07`) next to `.ctor(RuntimeType)`. Both are single-`IntPtr` structs.
- `MethodBase.GetMethodFromHandle(RuntimeMethodHandle, RuntimeTypeHandle)` (`0x06004953`) -> `RuntimeMethodInfo.GetMethodFromHandleInternalType(method, type)`; it throws `ArgumentException` for a null or unknown handle.
- `RuntimeMethodHandle.GetFunctionPointer()` (`0x06001AFF`) -> private `static extern IntPtr GetFunctionPointer(IntPtr m)` (icall, compiles the method).
- `Module.ModuleVersionId` is implemented by `RuntimeModule.GetModuleVersionId` (`0x06004DD8`), `Module.ResolveMethod(int, Type[], Type[])` by `RuntimeModule.ResolveMethodToken` (`0x06004DE2`).
- `Marshal.PtrToStringUTF8(IntPtr)` exists (`0x060041BF`) and so does `PtrToStringUTF8(IntPtr, int byteLen)` (`0x060041C0`), which the raid report uses to read the native name arena.

Implementation (`NativeMethodResolver`): one cached `DynamicMethod` (`ldarg.0; newobj ctor; ret`, skip visibility) per handle type, then `GetMethodFromHandle`. `SelfTest` runs at start: it round-trips a probe method and checks `ftj_method_declaring_type` against `Type.TypeHandle.Value`, so a mismatched runtime turns the mod off with one error instead of recording garbage.

Key resolution (`ReflectionKeys.MaterialiseMethod`) does not pass generic arguments to `Module.ResolveMethod`: on CoreCLR (checked by the unit tests) a MethodDef token ignores them, and the Mono behaviour is UNVERIFIED. It resolves the open method by token, closes the declaring type with `MakeGenericType`, maps the handle with `GetMethodFromHandle(handle, closedType.TypeHandle)` and closes the method with `MakeGenericMethod`.

## Raid stage poll (raid JIT report)

Verified 2026-11-28 against EFT 0.16.9.40743 (`Assembly-CSharp` MVID `cc2d80b06d5b4cb1a5816d2cc901d4c7`, `Comfort` MVID `48b1db9873f04ce8b3bad0c383343f52`) with the decompiler, and compiled against the installed assemblies. `RaidTelemetry.PollStage` runs once per frame while the telemetry runs and uses no Harmony patch. The method follows the KB note `$TARKOV_KB/raid-lifecycle/raid-detection-by-game-status.md`.

| Symbol | Token | Use |
|---|---|---|
| `Comfort.Common.Singleton<T>.Instantiated` (static property, reads a static field) | `0x17000037` | Guard before reading the singleton; allocation-free. |
| `Comfort.Common.Singleton<EFT.AbstractGame>.Instance` | | The running game. |
| `EFT.AbstractGame.Status` (property) | `0x170012A3` | `GameStatus` of the game; `AbstractGame` is `0x02000FCE`. |
| `EFT.GameStatus.Started` | enum type `0x02000FCF` | Set after `PrepareSession` returned: the raid is playable. |
| `EFT.BaseLocalGame<EFT.EftGamePlayerOwner>` | generic type `0x0200126C`, `EftGamePlayerOwner` `0x0200129E` | The type test that separates a raid (offline `LocalGame`, Fika `CoopGame`) from the hideout (`HideoutGame`). |

Stage rule (`ftj_telemetry_set_stage`): 0 = loading from `LocalGameMatching`; 1 = gameplay when `Status == Started` and the game is a `BaseLocalGame<EftGamePlayerOwner>`; 2 = ending the first frame after that stops holding (Status leaves `Started`, or the singleton is gone or replaced). The stage never goes back. The report is written at the next `OnApplicationLoaded` postfix (or at application quit). Not run in game yet: the stage durations in `summary.txt` are UNVERIFIED until a raid report was read.

## Known limits (UNVERIFIED unless stated)

- Shared-generic compiles (`System.__Canon` arguments) are keyed with `object` in place of `__Canon`; a type whose constraints reject `object` fails to resolve at prewarm and is evicted (re-recorded the next time it compiles).
- A native crash while compiling an entry cannot be caught; the same entry would crash every launch. No crash guard exists yet.
- JIT-time static constructors run in the menu earlier than in vanilla; a constructor that depends on raid state throws and quarantines its method.
