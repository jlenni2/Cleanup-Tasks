# JHIDE

Hides cluttered topo objects by moving them to a frozen copy of their layer (`<layer>-HIDE`).
Built for dense areas where only a few points or labels need to show on the plot.

**Status:** v1 draft, not yet built or tested in Civil 3D.

## Requirements
- Civil 3D 2025 on the .NET 10 update line (Civil 3D 2025.2.7 or later)
- .NET SDK 10.0.403 (pinned in `global.json`)

## Build and load
1. Build in Visual Studio or with `dotnet build -c Release`.
2. In Civil 3D, run `NETLOAD` and pick `bin\Release\net10.0-windows\JHide.dll`.
3. Run `JHIDE`.

If the Autodesk references don't resolve, check `AcadDir` in `JHide.csproj`, or copy the reference block from a project that already builds.

## Usage
`JHIDE [Hide/Unhide/Count/Types] <Hide>`

| Option | What it does |
|---|---|
| **Hide** | Select objects. Each one moves to `<its layer>-HIDE`. The layer is created as a copy of the source (color, linetype, lineweight, transparency, plot style, description) if it doesn't exist, then frozen. The original layer name is stored in the object's XData (app name `JHIDE`). |
| **Unhide** | `[All/Layer/Pick]`. Puts hidden objects back on their original layers. Pick temporarily thaws the `-HIDE` layers so you can select, then freezes them again. |
| **Count** | Prints how many objects JHIDE has hidden, per `-HIDE` layer and per type. |
| **Types** | Toggles which types Hide selects: Points, Text, Linework, LEaders, All. Default: Points. Remembered until AutoCAD closes. |

Point labels hide with their point; they can't be moved separately.

### Skipped automatically
- Objects already on a `-HIDE` layer
- Objects on locked layers (reported)
- A `-HIDE` layer that is the current layer isn't frozen (warning printed)

## Unverified details
- The DXF name `AECC_COGO_POINT` used in the selection filter.
- Whether `ACA\AecBaseMgd.dll` is needed as a reference.

## Test checklist
- [ ] Hide points from two source layers: `-HIDE` layers created with matching properties and frozen
- [ ] Count reports correct totals
- [ ] Unhide Pick, Layer and All each restore points to their original layers
- [ ] Locked-layer and current-layer cases report correctly
- [ ] A single `U` after Hide undoes the whole command
