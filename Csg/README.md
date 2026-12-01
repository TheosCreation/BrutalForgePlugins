# CSG plugin

`BrutalForge.Csg` owns the boolean algorithms, native Manifold dependency, brush component, scene evaluation, mesh baking, picking geometry, and acoustic contribution. `BrutalForge.Csg.Editor` owns menus, inspectors, face handles, outlines, extrusion, and vertex/edge/face mesh editing (see `Engine/CSG.md`). Neither engine assembly references either plugin assembly.

TrenchBroom parity (grid on brush faces, grid keys, material browser with face painting and material creation, and the
roadmap) is in [TrenchBroom parity](#trenchbroom-parity).

The component keeps its existing `Engine.CsgBrush` storage ID and C# namespace for compatibility. Existing scene and prefab files need no migration. Runtime plugins register components before scene loading. Editor plugins then register tools through `EditorPluginContext.RegisterSceneTool`.

The engine exposes general component registration (`BuiltinComponents.Register<T>`), procedural boundaries (`ISceneGeometryProvider`), and editor tools (`IEditorSceneTool`). Polygon shading and triangle occlusion stay in the engine as shared rendering services. Boolean operations and brush rules belong to the plugin.

## Roads

`Engine.Road` (`Scenes/Road.cs`, **Create Object > CSG > Road**) is a road along a spline: a centripetal Catmull-Rom curve
through its control points (smooth corners that never loop or overshoot), built into a flat deck with side skirts
(**Thickness**, reaching below uneven ground) and end caps, plus static collision, at scene load (`RoadGeometryProvider`).
It needs no assets but a texture (Engine.Texture2D): the texture runs across the **Width** (u 0 to 1, left to right) and
repeats every **Texture Length** along the road (0 = the width, an undistorted square). The surface's material key is the
texture's asset path, with a Retro material registered for it. Bends tighter than half the width pinch the inner edge
instead of folding it. In the editor, the road's curve shows while it is selected; with **Edit Points** on, click a point to select it and move it with the move gizmo, or drag a point
across the ground (Shift: up/down), Ctrl+click to add a point after the last, Alt+click a point to remove it; the
inspector lists the points (insert, remove, reverse) and the texture. `--road-test` covers the mesh, point editing and
New Starting Island's road.

Build the package and update an existing local installation in a game:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Plugins/tools/Build-CsgPackage.ps1 -Configuration Debug -InstallProject Games/MyGame
```

The package contains separate runtime and editor assemblies plus Manifold's managed and native libraries. Games that call CSG APIs directly reference the runtime plugin only. Installed projects load the runtime entry point through their enabled plugin lock entry. Restart a running editor after rebuilding engine contracts or updating the package.

Validation:

```powershell
dotnet run --project Plugins/Csg/Tests/CsgPlugin.Checks/CsgPlugin.Checks.csproj -c CsgValidation -p:SkipPluginRegistry=true
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c CsgValidation -p:SkipPluginRegistry=true
dotnet .build/bin/BrutalForge.Tests/CsgValidation/net10.0/BrutalForge.Tests.dll --csg-boolean-test
dotnet .build/bin/BrutalForge.Tests/CsgValidation/net10.0/BrutalForge.Tests.dll --csg-editing-test
dotnet .build/bin/BrutalForge.Tests/CsgValidation/net10.0/BrutalForge.Tests.dll --csg-mesh-test
```

`WalkingSimGeometry.json` (in `Plugins/Csg/Tests/CsgPlugin.Checks`) records boundaries and acoustics from the pre-extraction sources for 26 reference scene/prefab files. Update those expectations only when intentionally changing level geometry. The boundary check starts without CSG references, verifies unknown brush data survives saving, then loads the installed runtime and editor plugins. It also verifies native Manifold loading and every stored geometry/acoustics fingerprint.

## Texture space

Brushes map textures tri-planarly at **Texture Scale** world units per repeat. **Texture Space: World** (the default) fixes the texture in the world, so neighbouring brushes line up. **Object** anchors it to the brush (the brush centre is a texture corner) and it moves, turns and scales with the brush: use it for textures laid out for one brush, such as a facade of window bays.

## CSG modeling tool

ProBuilder-style constructive solid geometry for the editor, shipped as a real
`.bfplugin` package. Wall-plus-door boolean cutouts are the primary use case.

TrenchBroom-style level editing (grid on brush faces, grid keys, material browser, face painting) and the plan for the
rest is in [TrenchBroom parity](#trenchbroom-parity).

### CSG mode

The **CSG** button at the end of the Scene view toolbar (or CSG / CSG Mode) turns on CSG mode
(`Csg.Editor/CsgModeTool.cs`): the snap grid is drawn on brush faces and the **CSG Tools** panel opens. The panel holds
every CSG option, in the standalone and the in-game Workshop editor alike:

- **Create**: pick Add, Subtract or Intersect and a shape, then drag on a brush face or the ground to draw the base (snapped
  to the grid; on a face the brush grows out of it, as in TrenchBroom), move the mouse to set the height, and click (or
  Enter). Shift keeps the tool for another brush; Esc cancels. New brushes get the material browser's current material.
- **Selection**: the brush's operation, Object / Vertex / Edge / Face mode, and the shape's own settings (size, steps,
  sides, angle, thickness, inner radius, roof style, pillar heights), edited live as one undo step per drag. The inspector
  hides the settings the shape does not use.
- **Modelling**: the element operations of the current mode, and **Bevel** (`Ctrl+B`): Amount and Segments (1 is a flat
  chamfer, more round it). Edge mode bevels the selected edges, Face mode the outline of the selected faces, Object mode
  every sharp edge. Convex edges are cut, concave edges filled; faces keep their material slots (`Geometry/CsgBevel.cs`).
- **Object**: Center Pivot (the origin moves to the brushes' centre, the brushes stay), Snap to Grid, Snap Edge to Edge
  (one object) and Combine (several).
- **Material**: the current material, the browser and face painting.

Select a generator and choose **Edit Shape in Scene** in CSG Tools or its component inspector. Click a point and use the
move gizmo. The wireframe follows the drag, and releasing commits one undoable edit. Escape cancels the drag.

- **Stairs** start straight. Move the bend point sideways to curve them. **Smooth collider** follows the treads around the turn.
  Existing Curved Stairs brushes keep their spiral settings.
- **Pillar** has editable cross-sections through its base, shaft and capital. Insert rings to add details, or reset the profile
  to edit the original base height, shaft width and capital height again.
- **Trim** sweeps an editable molding profile along an open or closed path. Move the path and profile points independently.
- **Floor Plan** generates walls around a closed footprint. Move or insert wall corners, then set thickness and height.
- **Roof** has gable, hip and shed styles. Move the eaves and profile, or add a perpendicular wing with an adjustable
  width and reach to form a valley.
- **Prefab Array** distributes linked prefab instances along a polyline. Assign a prefab, then set spacing and edit the
  path in the scene view. The generated instances save as child objects.

### Status

| Layer | State |
| --- | --- |
| Boolean engine | Done (Manifold native + BSP fallback) |
| Brush mesh generation | Done (`Geometry/CsgBrushes.cs`) |
| `CsgBrush` component | Done (`Scenes/CsgBrush.cs`) |
| Editor plugin contract | Done (`Editor.Contracts/IEditorPlugin.cs`, `Editor/EditorPluginLoader.cs`) |
| CSG plugin + menu registration | Done (`Plugins/Csg/BrutalForge.Csg`) |
| `GameMesh` writer + CSG bake | Done (`Assets/GameMesh.Save`, `Geometry/CsgMeshBake.cs`) |
| Load-time geometry emission | Done (`Scenes/CsgSceneEmission.cs`, wired into `SceneGeometryLoader`) |
| CSG Apply menu + bake | Done (`Plugins/Csg/BrutalForge.Csg` CSG / Apply) |
| Regression checks | Done (`--csg-boolean-test`) |
| Live preview in scene view | Done (shared scene presenter) |
| Brush face handles / dimensions / extension / adjoining brush extrusion | Done (`T`, brush inspector) |
| Multi-object grouping | Later |
| Editable mesh brushes: vertex / edge / face selection, gizmo move/rotate/scale, extrude, inset, subdivide, connect, loop cut, merge, weld | Done (`Geometry/CsgEditableMesh.cs`, `Csg.Editor/CsgMeshEditor.cs`, `--csg-mesh-test`) |
| Bevel (chamfer and round, edges / face outline / all edges) | Done (`Geometry/CsgBevel.cs`, CSG Tools panel, `Ctrl+B`) |
| Generated shapes: wedge, cone, pipe, curved stairs, arch, pillar, roof | Done (`Geometry/CsgShapes.cs`) |
| CSG mode: toolbar toggle, face grid, CSG Tools panel, drag-to-create | Done (`Csg.Editor/CsgModeTool.cs`) |
| UV editing, bridge, collapse, open (non-solid) meshes, polygon/path/trim/array/floor-plan generators | Later |

### Brush editing

Select a brush and press **T**, or use **Edit Brush Faces (T)** in its inspector.
Drag a face to extend or shrink that side while the opposite side stays fixed.
Scene grid snapping applies in world units; hold **Shift** for fine movement without snapping.
The handles follow rotated, scaled, and mirrored parents. Brush edits update the live boolean preview.

**Dimensions (world)** edits the full width, height and depth. Sphere handles retain a
uniform radius; cylinder handles retain a circular cross-section and independent height.
The component's raw `size` field remains half extents/radius for serialization compatibility.
A local `center` offset lets face edits preserve the entity pivot, transform and children.

Set **Extend distance** and click **-X / +X / -Y / +Y / -Z / +Z** for exact face changes.
Negative distances shrink that face. For additive or subtractive boxes, enable
**Create adjoining brush** to extrude a new child brush with the same material and operation.
Extrusion requires a positive distance. Each handle drag or extrusion is one undo step;
settings survive JSON save/reload. Selected brush bounds stay visible, including cutters:
blue for Add, orange for Subtract, purple for Intersect.

### Mesh editing (ProBuilder / Blender style)

Any brush converts to an editable **Mesh** brush (`shape: Mesh`, polygon data in the `mesh`
string field, relative to `center`). Use **Convert to Editable Mesh** in the inspector, press **Tab**
in the scene view, or create one with **CSG / Editable Mesh**. Conversion keeps placement and makes
clean topology (stairs become one profile face per side, one face per tread and riser).

| Input (scene view, brush selected) | Action |
| --- | --- |
| Tab | Toggle object / element editing |
| 1 / 2 / 3 | Vertex / edge / face mode (selection carries over) |
| Click, Shift+click | Select, toggle |
| Alt+click | Edge loop (vertex/edge mode) or face loop (face mode) |
| Drag empty space | Box select front-facing elements; Shift adds, Ctrl removes |
| A / Alt+A | Select all / clear |
| W / E / R | Move / rotate / scale gizmo on the selection (grid snap, Shift bypasses) |
| Shift+drag move gizmo (faces) | Extrude and move |
| Ctrl+E / Ctrl+I | Extrude / inset selected faces |
| Ctrl+R | Loop cut through the hovered edge |
| Ctrl+J | Connect selected edges |
| Ctrl+M | Merge selection to its center |

The inspector also offers Subdivide Faces/Edges, Weld (merge by distance), and a numeric
selection-center field. Each drag or operation is one undo step. Edits keep the mesh closed, so
mesh brushes work as Add, Subtract or Intersect brushes. Closed meshes use native Manifold;
open or non-manifold meshes fall back to the BSP solver and the inspector warns about them.
Faces may be concave (ear-clipped). T-mode bounds handles and Extend buttons scale mesh vertices.

### Face materials, hidden faces and texture scale

Mesh brushes can give individual faces their own material. A face stores a slot: 0 is the brush **Material**, n is
**Face Materials** entry n, and -1 is **Hidden**. Hidden faces stay solid and collide, but they are never drawn; use them for
sides that sit against other geometry. In face mode, choose a slot and click **Assign to Faces**. Extrude, inset, subdivide,
connect and weld give new faces the slot of the face they came from. Painted meshes enter Manifold with a per-(brush, slot)
vertex property, so the boolean never re-triangulates across a material border. The result is then split into one part per
(material, texture scale). **Texture Scale** is world units per texture repeat for the brush's tri-planar UVs (default 1).

`CsgMeshConversion` turns render triangles into a closed mesh brush without moving any visible surface. It tries the welded
mesh as it is, then caps flat holes (deleted hidden faces) as Hidden faces, then thickens the surface 5 cm inward into a
shell with Hidden back and rim faces. Coplanar neighbouring triangles with one material merge into polygon faces when the
brush's ear clipper reproduces them exactly. `--csg-remake-level <level> <model root> [--write] [--carry <edited level>]
[--output <path>]` applies it to a placed model instance (pieces split per material are rejoined, foliage stays a mesh, the
instance is unlinked), checks every brush against the source surface, round-trips the file, and backs up before writing.
`--level-render-compare <before> <after> <folder> [x,y,z ...]` and `--level-pick` render and inspect two versions of a level.

### Architecture

The editor never references a game or plugin assembly. Runtime holds the
geometry math and the component; the editor discovers them through contracts.
The plugin supplies editor UI through a new editor-plugin contract (shared contracts), mirroring how `ISceneViewport` lets a game extend the scene view.

#### Boolean engine (done)

`BrutalForge.Runtime.Geometry`:

- `CsgManifold` — Manifold-backed brush combination using the `ManifoldNET`
  NuGet (`manifoldc.dll` + `tbb12.dll`, win-x64). Brushes build through
  Manifold's native `Cube` / `Cylinder` / `Sphere` and combine with its
  guaranteed-manifold booleans; the result is read back as triangle polygons.
- `CsgSolid` — closed solid as a polygon list. `Union` / `Subtract` /
  `Intersect` / `Inverse` on a BSP tree (ported from evanw/csg.js, MIT). This
  is the managed fallback when the native runtime is absent.
- `CsgPolygon` — convex planar loop; carries `Surface` for material assignment.
- `CsgPlane` / `CsgNode` — BSP split + tree helpers.
- `CsgBrushes.Box` / `.Sphere` / `.Cylinder` — watertight brush solids for the BSP path.
- `CsgSolid.Triangulate()` — flat-shaded triangles for baking/volume.

`CsgBrush.Combine` uses `CsgManifold` when `CsgManifold.Available`, else the BSP.
The native runtime is copied from the package via `BrutalForge.Runtime.csproj`.

Orientation: outward-facing counter-clockwise, matching the renderer's OpenGL
CCW front faces. `CsgTriangle` normals are face normals, so CSG output is
flat-shaded.

#### Component (done)

A `CsgBrush` component (`Scenes`) holds shape + dimensions + local center + `Operation`
(Add / Subtract / Intersect) + material + collider flag. A solid is an entity
with one or more `CsgBrush` components combined in declaration order. The
boolean runs at bake time in the editor and at load time in the player.

#### Editor plugin contract (done)

`IEditorPlugin` + `EditorPluginContext` live in `Editor.Contracts`. The editor
loads enabled installed plugins whose assembly exposes an `IEditorPlugin`
(`Editor/EditorPluginLoader.cs`), calling `Initialize` with a context that
exposes `Scene`, `Selection`, `Change` (undo), `RegisterMenu` and `Select`.
Editor-only plugins omit `entryType`, and `PluginRuntime.Load` now skips
plugins with an empty `entryType` so the player ignores them. The CSG tool
ships as `Plugins/Csg/BrutalForge.Csg` with menu items under **Create Object**.

#### Editor workflow

- **Create Object / CSG** menus create box/cylinder/sphere brushes; set operation in the inspector.
- Live boolean preview through the shared `PrimitiveScenePresentation` path.
- **Apply** bakes the boolean to a `.bgm` mesh asset + `Engine.Mesh` entity +
  MeshCollider, then clears the brush components.

#### Next: load-time emission (done)

`CsgSceneEmission.Append` reads active `CsgBrush` entities, combines them into one
solid (declaration order), bakes a `GameMesh`, and appends a `MapSurface` plus
`CollisionTriangle`s to the `SceneGeometry`. `SceneGeometryLoader.Load` calls it
before `Finish`, so authored CSG brushes render and collide without a manual bake.
Grouping is one solid per scene for now; a group field arrives with the inspector.

### Verify

```powershell
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c AttackValidation -v quiet
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --csg-boolean-test
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --csg-editing-test
```

## TrenchBroom parity

Goal: a mapper who knows TrenchBroom can build levels in the BrutalForge editor and in the in-game Workshop editor without
relearning the basics. Brush editing lives in the CSG plugin (`BrutalForge.Csg`, `BrutalForge.Csg.Editor`). Both editors are
the same `EditorApp` and load the plugin. The inspector, prefabs and the content browser stay for game objects: TrenchBroom's
point entities are our prefabs.

Sources: the TrenchBroom manual (https://trenchbroom.github.io/manual/latest/), its generated shortcut list
(`manual/latest/shortcuts.js`), the face and grid shaders (`app/TrenchBroom/resources/shader/Face.fragsh`, `Grid.fragsh`,
`GridCommon.fragsh` in https://github.com/TrenchBroom/TrenchBroom), the Bloodthief mapping guide
(https://blargis.github.io/bloodthief_docs/ and its source repository), and the dumptruck_ds "TrenchBroom 2 Tutorials"
playlist. The video pages expose only titles, so they add nothing beyond the manual.

### Units and grid

TrenchBroom maps use Quake units: a player is 56 units tall, about 32 units per metre. Our world is in metres. Grid sizes
keep TrenchBroom's powers of two and its 1-9 presets, converted at 32 units per metre:

| Key | TrenchBroom | Here |
| --- | --- | --- |
| 1 | 1 | 1/32 m |
| 2 | 2 | 1/16 m |
| 3 | 4 | 1/8 m |
| 4 | 8 | 1/4 m |
| 5 | 16 (default) | 1/2 m |
| 6 | 32 | 1 m |
| 7 | 64 | 2 m |
| 8 | 128 | 4 m |
| 9 | 256 | 8 m |

`+` / `-` (also `]` / `[`) double and halve the grid, from 1/64 m to 64 m. `0` shows and hides the grid; `Alt+0` toggles
snapping. The grid size is the editor's snap step: moves, face drags and brush handles snap to it.

The 3D view draws the grid on brush faces, as TrenchBroom's face shader does: the plane comes from the face normal's largest
axis, lines are anti-aliased with screen-space derivatives, a major line falls every 2 m (64 units; every line when the grid is
coarser), minor lines fade out where cells get smaller than a few pixels, and the grid fades with distance. Each line is dark on
bright surfaces and light on dark ones, judged from a copy of the view under it. It shows while the grid is shown (`0`).

Implementation: `MapSurface.Brush` marks CSG surfaces; `SceneRenderer.FaceGridSize` (set through `ISceneViewport.SetFaceGrid`
from the snap step) draws `Engine/BrutalForge.Runtime/Shaders/editor-face-grid.glsl` over them in editor scene views only.
Projects drawn by `PrimitiveScenePresentation` (no game viewport) do not draw it yet.

### Keys

Our scene view keeps its Unity-style transform keys (Q view, W move, E rotate, R scale, T rect) and its right-mouse fly
camera (WASD, Q/E); middle-drag pans, as in TrenchBroom. TrenchBroom keys that do not collide with them are used as-is; colliding ones are listed with ours.

| Action | TrenchBroom | Here |
| --- | --- | --- |
| Grid larger / smaller | `+` / `-` | `+` / `-`, `]` / `[` |
| Grid size presets | `1`-`9` | `1`-`9` (in mesh element mode `1`-`3` pick vertex/edge/face) |
| Show grid / snap | `0` / `Alt+0` | same |
| Duplicate | `Ctrl+D` | `Ctrl+D` with the Hierarchy focused |
| Delete | `Del` | `Del` with the Hierarchy or Scene view focused |
| Move objects by grid | arrows, `PgUp`/`PgDown` | planned |
| Duplicate and move | `Ctrl`+arrows | planned |
| Brush (shape) tool | `B` | CSG Tools panel: pick a shape, drag the base, move for the height, click |
| Clip tool, toggle side, apply | `C`, `Ctrl+Return`, `Return` | planned |
| Vertex / edge / face tool | `V` / `E` / `F` | Tab then `1`/`2`/`3` (editable mesh) |
| Rotate / scale / shear tool | `R` / `T` / `G` | `E` / `R` gizmos; shear planned |
| Flip horizontal / vertical | `Ctrl+F` / `Ctrl+Alt+F` | planned |
| UV lock | `U` | planned |
| Hide / isolate / show all | `Ctrl+Alt+I` / `Ctrl+I` / `Ctrl+Shift+I` | planned |
| Group / ungroup | `Ctrl+G` / `Ctrl+Shift+G` | planned |
| Select touching / inside | `Ctrl+T` / `Ctrl+E` | planned |
| Convex merge / subtract / hollow / intersect | `Ctrl+J` / `Ctrl+K` / `Ctrl+Shift+K` / `Ctrl+L` | planned (brush operations exist as Add/Subtract/Intersect brushes) |
| Focus selection | `Ctrl+U` | `F` |
| Cycle 2D/3D view | `Space` | planned |
| Reset texture alignment | `Shift+R` | planned |
| Nudge / rotate texture | arrows / `PgUp` `PgDown` with face selected | planned |

### Material browser

TrenchBroom's texture browser is a material browser here, and it can create materials. **CSG > Material Browser** opens it
in both editors.

- Tiles show every `Engine.Material` with its thumbnail. Search matches all space-separated words. **Used** shows only
  materials on brushes in the scene. A yellow border marks materials in use, a red border the current material.
- Clicking a material makes it current and applies it, as in TrenchBroom: to the selected faces of an editable mesh brush
  (face mode), otherwise to every face of the selected brush.
- **Paint** (or `P` with the scene view hovered): click a brush face in the 3D view to give that face the current material.
  Primitive brushes become editable meshes so a single face can differ. `Alt`+click picks the face's material instead.
- New brushes from the CSG menu use the current material.
- Right-click a tile to open the material in the inspector.
- Painting picks additive brushes. A face carved by a Subtract brush belongs to no brush face here, so painting there paints
  the additive face behind it.
- **New** creates a material in the project's (or draft's) `Materials` folder from a name and an optional texture, makes it
  current, and opens it in the inspector for its shader and settings.
- In the in-game editor the browser also lists the game's own materials, which its content browser hides.

Code: `CsgMaterialBrowser` (window, paint mode), `CsgMaterials` (brush and face material references), `CsgFacePicking` (ray to
brush face). The editor supplies assets, thumbnails, material creation and the selection through `EditorSceneToolContext`;
scene tools get `DrawScene` every Scene view frame and `DrawWindows` every editor frame (`IEditorSceneTool`).

### Parity matrix

| Area | TrenchBroom | Status |
| --- | --- | --- |
| Grid on brush faces | face shader grid, major lines, fade | done |
| Grid size keys and presets | `+`/`-`, `1`-`9`, `0`, `Alt+0` | done |
| Material browser | browse, filter, used/current marks, apply to faces/brushes | done |
| Material creation | (not in TrenchBroom) | done |
| Paint faces by clicking | Alt-click attribute transfer | done (Paint mode, Alt-click picks) |
| Drag to create brushes | Simple Shape tool, height = grid size, Shift for height | next |
| Shapes | cuboid, stairs, arch, cylinder, cone, spheroid | box, sphere, cylinder, stairs exist; arch, cone next |
| Face selection | modifier-click faces across brushes | face mode on one mesh brush; multi-brush next |
| Face drag (extrude/resize) | face handles, split with modifier | done (T handles, Shift-drag extrude in mesh mode) |
| Clip tool | 3 points on faces, front/back/both | next |
| Vertex, edge, face tools | handles, lasso, snapping, fusing | done for mesh brushes (ProBuilder-style) |
| CSG convex merge, subtract, hollow, intersect | destructive brush operations | live Add/Subtract/Intersect brushes; destructive commands next |
| Per-face UV: offset, scale, rotation, flip, align, justify, fit | face attribute editor and UV editor | next: needs per-face UV data (below) |
| UV lock | keep UVs fixed while editing | after per-face UV |
| Move/duplicate by grid with keys | arrows, PgUp/PgDown, Ctrl variants | next |
| 2D orthographic views (XY, XZ, YZ) | 1-4 pane layouts | later |
| Groups, linked groups, layers, hide/isolate | full | later (hierarchy covers part) |
| Entity browser, links | FGD entities, target lines | prefabs + content browser; link lines exist for game relations |

### Data model changes still needed

- Per-face texture attributes on mesh brushes: offset (u, v), scale (u, v), rotation, and projection (paraxial like Quake, or
  face-aligned like Valve 220). Today a brush has one tri-planar Texture Scale and Texture Space. The face attributes must be
  stored per face beside the material slot, survive extrude/inset/subdivide/weld like slots do, and drive `CsgMeshBake` UVs.
- Destructive CSG (convex merge, subtract, hollow, clip) produces new convex mesh brushes; new faces take the material and
  attributes of a matching input face, otherwise the current material.
