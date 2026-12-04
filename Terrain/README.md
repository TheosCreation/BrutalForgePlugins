# Terrain plugin

Low-poly heightfield terrain for PS1-style outdoor areas. `BrutalForge.Terrain` owns the `Engine.Terrain`
component, heightfield data, brushes, mesh/collision emission and picking. `BrutalForge.Terrain.Editor`
owns the Create Object menu entry and the sculpt/paint scene tool. Neither engine assembly references them.

## Use

1. **Create Object > Terrain > Terrain**. Set **Size**, **Resolution** (cells per side; coarse = chunkier),
   **Material** (e.g. a grass material) and **Texture Scale** (local units per texture repeat).
2. Click **Sculpt / Paint** in the Terrain inspector, then drag LMB over the terrain in the Scene view.
   - Modes: Raise, Lower, Smooth, Flatten, Paint (vertex colour or material layers).
   - Material layers blend smoothly: the brush has a soft falloff and an **Opacity** the stroke settles at
     (0.5 leaves half of what is underneath showing); **Strength** sets how fast it gets there. Weights are stored
     per height sample (`weights`) and drawn as blended overlays over the base material, in layer order.
   - Ctrl inverts Raise/Lower, erases colour paint to white and paints the base material back. Shift smooths. RMB still flies the camera.
   - The terrain mesh updates live while you drag. Only the rows under the brush are rebuilt and uploaded
     (`TerrainHeightfield.UpdateMesh`, `ISceneViewport.PreviewGeometry`), and the scene is written once, on release,
     without a scene reload. Viewports without live previews show a brush wireframe and reload after the stroke.
     Scene-view picking refreshes on the next click; editor physics collision refreshes on the next scene reload.
   - Each stroke is one undo step.
3. **Generate**: Add Hills (value noise), Flatten All, Clear Paint, Terrace (round heights to a step for blocky hills).

**World Texture** maps the texture from world position instead of the terrain's own, so neighbouring terrains with the
same Texture Scale line up whatever their sizes (New Starting Island's outer grass is seven such tiles).

**Grass**: set **Grass Material** (a `Native/Foliage` material, so blades sway in the level's `Wind`) to scatter
thin tapered blades over the terrain, **Grass Density** per square unit, around **Grass Height** tall and
**Grass Width** wide. Blades grow where the base material shows and thin out over painted layers, so a painted dirt
path stays bare. They are placed the same way on every load, take the terrain's normal and vertex colour (darker at
the root), cast no shadows and are culled per render chunk (`TerrainGrass`, at most 400,000 blades per terrain).
Live sculpt previews move only the ground; grass follows on the next scene reload.

**Flat Shading** gives faceted triangles; off gives Gouraud-smoothed normals. Changing **Resolution** resamples the
existing shape. Heights and colours are stored in the scene (`heights` / `colors`, base64), so levels and workshop
items stay self-contained; the inspector hides those raw fields.

## Runtime

At scene load, `TerrainGeometryProvider.Append` adds one `MapSurface` (vertex colours, planar UVs) and, when
**Collider** is on, static `CollisionTriangle`s. The game's physics world builds its Jolt static mesh from those
triangles, so the player, bodies and weapon rays collide with the terrain. Imported (non-native) level transforms
are mirrored on Z the same way as CSG brushes. `TerrainSculpt` is runtime code, usable by an in-game creator.

## Package

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Build-PluginPackage.ps1 -Plugin Plugins/Terrain/BrutalForge.Terrain -InstallProject Games/MyGame
```

`Plugins/tools/Build-PluginPackages.ps1` also builds it. After rebuilding, restart a running editor.

## Verify

```powershell
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c AttackValidation -v quiet
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --terrain-test
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --terrain-level-test
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --terrain-sculpt-preview-test
```
