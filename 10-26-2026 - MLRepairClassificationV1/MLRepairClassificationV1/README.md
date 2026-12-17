# MLRepair Classification V1

Diagnostic-only component classifier for AutoCAD/Civil 3D 2025 and 2027.
The same source code builds for both; each version needs its own build (see Build).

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
- .NET 10 SDK (pinned to 10.0.403 in `global.json`, same as FeatureLinkV4)
- AutoCAD or Civil 3D installed for each version you build for:
  - **2025** must be patched to Civil 3D 2025.2.7 / AutoCAD 2025.1.4 or later
    (the .NET 10 update). Unpatched 2025 runs .NET 8 and will not load this DLL.
  - **2027** runs .NET 10 out of the box.

From PowerShell:

```powershell
.\build.ps1                      # Civil 3D 2025 (default)
.\build.ps1 -AcadVersion 2027    # Civil 3D 2027
```

Output:

| Version | DLL |
|---|---|
| 2025 | `bin\Release\2025\MLRepairClassificationV1.dll` |
| 2027 | `bin\Release\2027\MLRepairClassificationV1.dll` |

A 2025 build does not load in 2027 and vice versa. 2027 is a new major release
(R26.0) and is not binary compatible with 2025/2026, so the DLL must be built
against that version's own `AcDbMgd.dll`/`AcMgd.dll`/`AcCoreMgd.dll`.
A 2025 build should also load in 2026 (same R25 series), but that is untested.

If AutoCAD is installed in a non-default location:

```powershell
.\build.ps1 -AcadVersion 2025 -AutoCADManagedDir "D:\Autodesk\AutoCAD 2025"
```

The project references `AcCoreMgd.dll`, `AcDbMgd.dll`, and `AcMgd.dll` with
`Private=false`; Autodesk assemblies are not copied into the output.
If a reference path is wrong, the build stops with a message naming the missing file.

## Testing status

The .NET 10 / 2025+2027 build setup compiles cleanly (0 errors, 0 warnings)
against Autodesk's official reference packages (`AutoCAD.NET` 25.0.2 for 2025,
26.0.0 for 2027). It has **not** yet been tested in a real install.

- [ ] Build on Windows with `.\build.ps1` (2025)
- [ ] NETLOAD the 2025 DLL in patched Civil 3D 2025 and run `MLREPAIRCLASSIFY`
- [ ] Build with `.\build.ps1 -AcadVersion 2027` (needs Civil 3D 2027 installed; no access yet)
- [ ] NETLOAD the 2027 DLL in Civil 3D 2027 and run `MLREPAIRCLASSIFY`
- [ ] Optional: try the 2025 DLL in Civil 3D 2026 (same R25 series, expected to load)

## Load and test

1. Build the project.
2. Start Civil 3D 2025 or 2027.
3. Run `NETLOAD` and select the DLL from the matching `bin\Release\<version>` folder.
4. Run `MLREPAIRCLASSIFY`.
5. Select the exploded components of one intended leader.
6. Review the command-line report and temporary colors.

Keep the DLL manually loaded during development. Do not add it to company-wide
startup files or deployment systems.
