# CLAUDE.md

Guidance for coding agents working on **FIREWALL**, a turn-based squad tactics browser game (Blazor WASM + the Yaeger engine).

**Design source of truth: [`docs/GDD.md`](docs/GDD.md).** Design changes go there via PR.

## Commands

```bash
git clone --recurse-submodules <repo>   # or: git submodule update --init
dotnet build
dotnet test
dotnet run --project src/Firewall.Web   # serves the app locally
dotnet tool restore && dotnet csharpier format .   # format (CI runs `dotnet csharpier check .`)
```

## Layout

- `src/Firewall.Rules`: pure C# rules library. No package or project references.
- `src/Firewall.Web/wwwroot/data/*.json`: game content (weapons, enemies, research, ...). Loaded into `GameData` at boot and linked into the rules tests; `GameData.Validate()` must return no errors. Records in `Firewall.Rules.Data` use `init` properties: source generation overwrites unset `init` props with `default`, so optional collections go through null-normalising backing fields and non-zero scalars are `[JsonRequired]`.
- Maps are text files in `wwwroot/data/maps/*.json` (rows top first; `GridPos` is +Y up). `MapParser` is the only parser, tile properties come from `data/tiles.json`, and each map must be listed in `GameDataFiles.Maps`. `MapTilemaps` renders a `TacticalMap` with Yaeger `Tilemap`s; the "Map Viewer" debug scene shows it.
- Map changes: only `TacticalMap.SetTile` changes tiles (it raises `TileChanged` and bumps `TacticalState.MapVersion`). Caches built from tiles (vision, move range, the targeting ring) compare against `MapVersion`; the tilemaps are redrawn when playback reaches the `TileChanged` event.
- Enemy AI: `UtilityAi` (`Tactical/UtilityAi.cs`) plays the enemy phase through regular commands. Its weights live in `data/ai_profiles.json`, one profile per `AiKind`; an enemy's `behavior` weights multiply them. It only knows what `State.EnemyVision` sees.
- Procedural maps: `MapGenerator` (`Tactical/MapGenerator.cs`) assembles a map from 10x10 blocks in `wwwroot/data/blocks/<biome>/*.json` (listed in `GameDataFiles.Blocks`, checked by `BlockLibrary.Validate`, loaded into `SceneContext.Blocks`). Blocks keep tiles 3-6 of every edge walkable, are one connected region, and use the map glyphs (`P`/`E` in `spawn-player` blocks, `O` in `objective` blocks, `e` anywhere). The result has a 1-tile `#` border, so a 3x3 grid gives 32x32 (+2 per road strip). The "Map Generator" debug scene reviews them.
- Mission setup: `MissionSetup.Create(MissionSpec, squad, data, rng, MissionMaps)` (`Tactical/MissionSetup.cs`) is the one pipeline for map, squad, pods, objective (`state.Rule`) and mission entities (civilians, Relay Node); the Skirmish menu and the campaign both use it. Objectives are in `Tactical/MissionObjectives.cs` (Rescue, Sabotage, Capture) and report per-objective `ObjectiveOutcome`s in `MissionResult.Objectives`. Parameters (civilians, turn limits) live in `data/missions.json`.
- Story missions (#34): `data/story/<id>.json` scripts (`StoryScript`, `Tactical/Story/`) drive Quiet Night, Relay Hunt and Hard Shutdown. `ScriptRunner` reacts to engine events (conditions: `missionStart`, `turnStart`, `unitEntersArea`, ...) and runs actions (`dialogue`, `spawnPod`, `restrictMoveTo`, `endMission`, ...) inside `TacticalEngine`, so it is deterministic and replayable. `StoryValidator` checks each script at boot. Dialogue plays through `DialogueRequested` events (`Dialogue/DialogueBox`); the "Story missions" debug scene launches them.
- `src/Firewall.Web`: Blazor WASM host and all presentation, built on Yaeger.
- `tests/Firewall.Rules.Tests`: xUnit tests.
- `external/Yaeger`: engine, a git submodule (excluded from csharpier via `.csharpierignore`).
- `tools/`: asset scripts (Python). Downloads go to `tools/.cache/` (git-ignored).

## Architecture rules

- `Firewall.Rules` never references Yaeger, Blazor or JS.
- Rules are deterministic given a seed: inject `IRandom`, never use `Random.Shared` or the clock.
- Presentation sends commands to the rules and plays back the resulting events.
- All Yaeger ECS components must be `struct`s.
- JSON uses System.Text.Json source generation (`JsonSerializerContext`). Reflection-based serialization breaks under Blazor trimming. CI greps for `JsonSerializer.Deserialize<T>` and `FromJsonAsync<T>`.
- Randomness: take an `IRandom` (`Pcg32Random`); use `Fork(label)` per subsystem so rolls don't shift each other.

## Scenes

- Scenes implement `IScene` (derive from `SceneBase`), own their own `World`, and move via `SceneManager.Push/Pop/Replace`. Overlays (`IsOverlay`) draw over the scene below, which is frozen and has its UI input suspended.
- Hang test scenes on the debug menu with `DebugScenes.Register("name", () => new XScene())`.
- Dims and fades must cover `UiSpace.CanvasRect` (letterbox bars included), not just the logical 1280x720.

## Prefer engine features over game-side code

Yaeger is maintained by this project's owner. If a browser gap blocks you, file an issue on
[Anras573/Yaeger](https://github.com/Anras573/Yaeger/issues) instead of building a large workaround.

## Yaeger browser notes

- Don't copy engine JS into this repo. `Yaeger.Browser` ships `_content/Yaeger.Browser/yaeger-browser.js` as a static web asset and runs the `requestAnimationFrame` loop.
- Call `await YaegerBrowser.InitializeAsync(Nav.BaseUri)` (base-relative, so GitHub Pages sub-paths work), then `YaegerBrowser.StartGameLoop(Action<double> tick)`. Call `StopGameLoop()` and dispose the surface on teardown.
- `BrowserRenderSurface.ClearColor` sets the clear colour. `SetCamera` flushes queued quads automatically.
- `UnifiedRenderSystem` and `CameraFollowSystem` live in `Yaeger.Core` and take an `IViewport` (`BrowserRenderSurface` implements it).
- Text: `BrowserTextRenderSurface` (Canvas 2D glyph atlas), `LoadFontAsync`, `TextLayout`.
- Input: `BrowserInputState` with `WasKeyPressed/Released` and `WasMouseButtonPressed/Released` edges. `YaegerBrowser.StartGameLoop` owns the input frame (it calls `BeginFrame()`/`EndFrame()` around every tick), so don't call them yourself.
- Audio: `IAudioOutput` / `BrowserAudioOutput` (WebAudio; unlocks on first gesture).
- Any `IRenderSurface` wrapper (e.g. `RenderStatsSurface`) must forward `GetTextureSize`. Otherwise it inherits the default "unknown size" and the engine silently skips its half-texel UV inset that stops neighbour bleed on tiles, sprite sheets and particles.
- Textures: `PreloadAsync`, `IsReady`, `GetTextureSize`, `GetLoadError`. Preload before the first frame to avoid white placeholders (the boot scene does this, plus fonts and manifests; see `Scenes/BootSteps.cs`). `TextureSampling` defaults to Linear + Clamp, no mipmaps.
- Particles can use atlas regions via `ParticleEmitter.UvMin/UvMax`.
- Limits: `UnifiedRenderSystem` draws whole textures, uniform-grid `SpriteSheet` frames, `Tilemap`s and `Text`, not arbitrary atlas sub-rects, so world textures are uniform 64x64 grids. `UiRenderSystem` is native-only, so UI draws game-side (hit-testing helpers in Core are fine). No gamepad in the browser.
- `index.html` keeps `<base href="/" />`; CI rewrites it for GitHub Pages.

## Bumping the Yaeger pin

```bash
cd external/Yaeger && git fetch && git checkout <commit-or-tag>
cd ../.. && dotnet build && dotnet test
git add external/Yaeger && git commit -m "Bump Yaeger to <commit>"
```

The pin must be `217a137` or later (browser parity, the half-texel UV inset, Yaeger #315/#317, `IInputState.IsMouseInside`, Yaeger #319, the game loop owning the input frame so edges survive into the screen pass, Yaeger #321, and `centroid` UVs so atlas neighbours don't bleed at minified tile edges, Yaeger #322/#323).
