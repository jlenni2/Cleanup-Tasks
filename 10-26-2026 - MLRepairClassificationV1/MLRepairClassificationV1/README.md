# MLRepair Classification V1

Diagnostic-only component classifier for AutoCAD/Civil 3D 2025 and newer.

## Command

`MLREPAIRCLASSIFY`

The command accepts an existing pickfirst selection or prompts for a selection.
It reports each object's proposed category, confidence score, reason, layer,
and color. It then displays temporary color overlays until Enter is pressed.
It does not create, erase, or modify drawing objects.

## Diagnostic colors

| Color | Classification |
|---|---|
| Red | Arrowhead |
| Blue | Leader shaft |
| Green | Landing |
| Yellow | Text/MText |
| Magenta | Text frame |
| Cyan | Existing MLeader |
| Gray | Unsupported or unresolved object |

## V1 rules

- `Text` and `MText` are text content.
- The first selected `Text` or `MText` with a positive height supplies the
  reference text height used in the report and connection-tolerance estimate.
- Native `MLeader` objects are recorded separately.
- A closed three-vertex polyline can be an arrowhead.
- Three connected lines forming a closed loop can be an arrowhead.
- Line-triangle arrowheads must also be adjacent to other selected linework.
- A `Solid` is an arrowhead only when adjacent to a selected line, open
  polyline, or spline.
- A hatch is treated as a lower-confidence arrowhead candidate only when it is
  adjacent to selected leader geometry.
- A closed polyline enclosing text can be a text frame.
- Lines, open polylines, and splines can be leader shafts.
- A short segment connected to a longer segment and ending near text can be a
  landing.
- Ordinary block references and Xrefs are recorded and ignored. Their internal
  definitions are never traversed.
- Block explode guidance appears only when core components are missing.
- Layer and color voting groups connected arrow and leader primitives into
  semantic components before counting votes; text breaks a tie.

## Known V1 limits

- This version assumes the selection normally represents one intended MLeader.
- Four-line and incomplete text frames are not assembled into a frame yet.
- Multiple line segments are classified, but full graph-based leader branch
  association is reserved for the next iteration.
- Hatch boundary shape is not deeply inspected in V1.
- Reconstruction is intentionally not included.

## Build

Requirements:

- Windows
- AutoCAD or Civil 3D 2025+
- .NET 8 SDK
- Read access to the AutoCAD managed DLL directory

From PowerShell:

```powershell
.\build.ps1
```

If AutoCAD is installed in a non-default location:

```powershell
.\build.ps1 -AutoCADManagedDir "D:\Autodesk\AutoCAD 2025"
```

The project references `AcCoreMgd.dll`, `AcDbMgd.dll`, and `AcMgd.dll` with
`Private=false`; Autodesk assemblies are not copied into the output.

## Load and test

1. Build the project.
2. Start Civil 3D 2025 or newer.
3. Run `NETLOAD` and select `MLRepairClassificationV1.dll`.
4. Run `MLREPAIRCLASSIFY`.
5. Select the exploded components of one intended leader.
6. Review the command-line report and temporary colors.

Keep the DLL manually loaded during development. Do not add it to company-wide
startup files or deployment systems.
