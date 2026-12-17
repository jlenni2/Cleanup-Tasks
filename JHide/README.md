# JHIDE

Hides cluttered topo objects by moving them to a frozen copy of their layer (`<layer>-HIDE`).
Built for dense areas where only a few points or labels need to show on the plot.

**Status:** v1. Compiles cleanly against the official Autodesk 2025 reference assemblies (AutoCAD.NET 25.0.2, Civil3D.NET 13.7.1175). Not yet tested in Civil 3D.

## Requirements
- Civil 3D 2025 on the .NET 10 update line (Civil 3D 2025.2.7 or later)
- .NET SDK 10.0.403 (pinned in `global.json`)

## Build and load
1. Build in Visual Studio or with `dotnet build -c Release`.
2. In Civil 3D, run `NETLOAD` and pick `bin\Release\net10.0-windows\JHide.dll`.
3. Run `JHIDE`.

The project references the Autodesk DLLs from `C:\Program Files\Autodesk\AutoCAD 2025` (same layout as FeatureLinkV4).
If Civil 3D is installed elsewhere, change `Civil3DInstallDir` in `JHide.csproj` or build with
`dotnet build -c Release -p:Civil3DInstallDir="D:\path\to\AutoCAD 2025"`. A wrong path stops the build with a message naming the missing DLL.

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
- `AECC_COGO_POINT` is the COGO point's DXF name (confirmed on the Autodesk forum), but using it in a
  `DxfCode.Start` selection filter is untested. If Hide won't select points, check this first.

## Test checklist
- [ ] Hide points from two source layers: `-HIDE` layers created with matching properties and frozen
- [ ] Count reports correct totals
- [ ] Unhide Pick, Layer and All each restore points to their original layers
- [ ] Locked-layer and current-layer cases report correctly
- [ ] A single `U` after Hide undoes the whole command
