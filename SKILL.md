---
name: gamecore-debug
description: Commercial-grade pure uGUI (zero OnGUI, zero Prefab, lazy-built) Debug & QA Suite PRO for Unity 6 — procedural SDF 9-slice rounded skin + iOS switches + 2 themes, draggable snap-to-edge Floating Bubble, 5 Dock modes + Resize + Opacity, 5000-log virtualized yasirkula Console (Channel pills, Regex, Touch CLI popup, Macros, Open IDE), Static & Live Instance Binding (RegisterObject), Step +1 Frame, Runtime Hierarchy + 3D/2D/UI Object Picker + Highlight Box, Multi-Graph Unity 6 Profiler + Memory Leak Diff Hunter, Deep Core Diagnostics (UI/Pool/Scene Jumper/Save JSON Editor/Audio/Web Network/EventBus), 6-file Bug Report + History, PIN Keypad, and Editor Debug.Log Auditor. Strips 100% on Release.
---

# GameCore.Debug Suite PRO (v2) Skill

## Commercial Shell & UX (Zero `OnGUI`, Zero Prefab)
- **Procedural 9-Slice SDF Skin (`DebugSkin`)**: Anti-aliased rounded cards with borders, iOS toggle switches, circular slider knobs, pill badges, `Obsidian Dark` & `High-Contrast` themes.
- **Draggable Snap-to-Edge Bubble**: Drag freely, snaps smoothly to left/right edge (persisted in `PlayerPrefs`), live FPS dot + `[I|W|E]` pills, red pulse flash on new Exceptions.
- **5 Dock Modes + Drag-Resize + Opacity**: Cycle `Bottom / Top / Right / Floating / Fullscreen` from Header; drag the top grip bar to resize; adjust `Opacity` (`35%–100%`) in `System`.
- **Triggers**: `F1` / `~` (PC), Tap Bubble, 3-finger hold (`0.6s`), Shake-to-Open (Mobile).
- **4-Digit PIN Keypad**: `CoreDebug.SetPinCode("1234")` (bypassed in Editor unless `enforceInEditor: true`).
- **100% Release-Stripped**: Active only under `UNITY_EDITOR || DEVELOPMENT_BUILD || GAMECORE_DEBUG`; `SecurityBuildPipeline.BuildRelease` automatically strips `GAMECORE_DEBUG`.

## 5 Built-In Tabs
1. **Console** *(yasirkula + Quantum Console style)*: 5,000-entry virtualized ScrollRect, auto-discovered `[Channel]` pills (1-tap Isolate / Mute), Regex (`.*`), Case (`Aa`), Exclude (`!term`), Timestamp toggle, floating `"↓ N new"` jump pill, inline tap-to-expand **scrollable** StackTrace + `Copy` / `Filter Same` / `Mute Tag` / `Open IDE` (Editor), bottom CLI bar with **Touch-Clickable Autocomplete Popup Drawer** (Mobile!), `↑`/`↓` History, `;` chaining (`cmd1; cmd2`), and persistent **Macros** (`macro boss = timescale 2; gc`).
2. **Cheats**: `TimeScale` slider + presets + **`Step +1F`** (advance exactly 1 frame!) + **Lag Spike (+150ms)** + `Force GC`, Fuzzy Search, **Draggable Persistent Pinned HUD**, `[DebugOption]` (static + instance, `Step`, `ReadOnly`, Sliders/Toggles/Enum Dropdowns), `[DebugCommand]` (static + instance + `async UniTask` + `Hotkey` + `Confirm`), and Fluent `DebugUIBuilder` sections (`StepperField`, `ColorField`, `Vector3Field`, `ResourceBar`, `TexturePreview`, `Table`, `DangerButton`).
3. **Hier (Hierarchy & Object Picker)**: Multi-scene (`Active + Additive + DontDestroyOnLoad`), Smart Search (`name`, `t:Tag`, `l:Layer`, `c:Component`), **On-Screen Multi-Ray `Pick` Mode** (`3D Physics` + `2D Physics2D` + `uGUI GraphicRaycaster` with `Cycle` depth) + **Screen-Space Highlight Box**, Breadcrumb jump bar, `Clone` / `Destroy` / `Copy Path` / `Reset Tr`, Specialized Inspectors (`RectTransform`, `Camera`, `Light`, `Canvas`, `Image`, `Text`, `Animator` live params, `ParticleSystem`, `AudioSource`), and deep `MonoBehaviour` reflection (`Object` jump links, `Array/List`, `[ContextMenu]` invoker).
4. **Core** *(All GameCore services unified in Foldouts)*: **`Core.UI`** (jump to View GameObject in Hierarchy + `Force Unblock`), **`Core.Pool`** (`Active/Inactive/Peak` + `[LEAK?]` badge + `Despawn All`), **`Core.Scene`** (**Scene Jumper** for all Build Settings scenes), **`Core.Storage`** (**Interactive Save JSON Viewer & Live Editor**), **`Core.Audio`** (Master + 5 channel mixer + Pause/Resume All), **`Core.Web` & `GCSB` Cache** (live Network Request Feed + Clear Caches), and **`Core.Events`** (live EventBus counter monitor).
5. **System**: **4-Graph Profiler** (`FPS`, `Frame ms`, `RAM MB`, `Draw Calls` with red Spike Markers & `Pause Graphs`), `FPS Cur/Min/Avg/Max/1%Low`, **Memory Leak Diff Hunter** (`Set Baseline` → `Δ` RAM/Textures/Materials/Meshes/Pools), **1-Click 6-File Bug Report** (`screenshot.png` + `logs.txt` + `device_info.txt` + `profiler_snapshot.txt` + `core_snapshot.txt` + `hierarchy_dump.txt`) + **Report History Browser**, Opacity, Theme, Target FPS (`15/30/60/120/Max`), and Quality dropdown.

## Live Instance Binding & Static APIs (No `#if` Needed!)
```csharp
using GameCore.DebugTools;
using UnityEngine;

// 1. Live Instance Binding (PlayerController, BossAI, BoardEngine — WeakReference safe!)
public sealed class PlayerController : MonoBehaviour
{
    [DebugOption("Player", "Move Speed", min: 1f, max: 30f, Step = 0.5f)]
    public float MoveSpeed = 8f;

    [DebugCommand("Player", "Heal Full", Hotkey = KeyCode.F2)]
    public void HealFull() => Hp = MaxHp;

    private IDisposable _debugHandle;
    private void OnEnable() => _debugHandle = CoreDebug.RegisterObject(this, "Player");
    private void OnDisable() => _debugHandle?.Dispose();
}

// 2. Runtime Actions, Toggles, Persistent Pins, CLI, Watches, PIN Lock & Bug Report Hook
CoreDebug.Register("Economy", "Add 1000 Gold", () => Economy.AddGold(1000), hotkey: KeyCode.F3);
CoreDebug.Pin("Economy", "Add 1000 Gold");
CoreDebug.Watch("Boss HP", () => $"{boss.Hp}/{boss.MaxHp}");
CoreDebug.SetPinCode("1234");
CoreDebug.OnBugReportCreated += folder => Debug.Log($"Upload report from: {folder}");
```

## Editor Companion Menus
- `GameCore -> Debug -> Toggle GAMECORE_DEBUG Symbol (Enable | Strip)`
- `GameCore -> Debug -> Strip GAMECORE_DEBUG (Prepare Release)`
- `GameCore -> Debug -> Check Debug Build Status`
- `GameCore -> Debug -> Log Channel Filter (Editor)` *(auto-discovers live PlayMode tags + Solo/Mute)*
- `GameCore -> Debug -> Project Debug.Log Auditor (Editor)` *(scans `Assets/**/*.cs` for stray `Debug.Log*` calls with 1-click IDE jump)*
