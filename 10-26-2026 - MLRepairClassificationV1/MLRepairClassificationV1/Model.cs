using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace MLRepairClassificationV1;

internal enum ComponentKind
{
    Unknown,
    Text,
    ExistingMLeader,
    Arrowhead,
    LeaderShaft,
    Landing,
    TextFrame,
    IgnoredBlock,
    IgnoredXref,
    IgnoredUnsupported
}

internal sealed class EntityInfo
{
    public required ObjectId Id { get; init; }
    public required string Handle { get; init; }
    public required string DxfName { get; init; }
    public required string Layer { get; init; }
    public required string ColorDescription { get; init; }
    public required Extents3d? Extents { get; init; }
    public ComponentKind Kind { get; set; } = ComponentKind.Unknown;
    public double Confidence { get; set; }
    public string Reason { get; set; } = "Not yet classified.";
    public double Length { get; set; }
    public double TextHeight { get; set; }
    public bool IsClosed { get; set; }
    public List<Point3d> Vertices { get; } = [];
    public Point3d? StartPoint { get; set; }
    public Point3d? EndPoint { get; set; }

    public Point3d Center
    {
        get
        {
            if (Extents is { } ext)
            {
                return new Point3d(
                    (ext.MinPoint.X + ext.MaxPoint.X) / 2.0,
                    (ext.MinPoint.Y + ext.MaxPoint.Y) / 2.0,
                    (ext.MinPoint.Z + ext.MaxPoint.Z) / 2.0);
            }

            if (StartPoint is { } start && EndPoint is { } end)
            {
                return new Point3d(
                    (start.X + end.X) / 2.0,
                    (start.Y + end.Y) / 2.0,
                    (start.Z + end.Z) / 2.0);
            }

            return Point3d.Origin;
        }
    }

    public double ExtentDiagonal
    {
        get
        {
            if (Extents is not { } ext)
            {
                return 0.0;
            }

            return ext.MinPoint.DistanceTo(ext.MaxPoint);
        }
    }
}

internal sealed class AnalysisResult
{
    public List<EntityInfo> Entities { get; } = [];
    public double ReferenceTextHeight { get; set; } = 1.0;
    public double ConnectionTolerance { get; set; } = 0.1;
    public string LayerVote { get; set; } = "<none>";
    public string ColorVote { get; set; } = "<none>";
    public double AssociationConfidence { get; set; }
    public string ReconstructionTier { get; set; } = "E — insufficient components";

    public IEnumerable<EntityInfo> Classified => Entities.Where(e =>
        e.Kind is not ComponentKind.Unknown and
        not ComponentKind.IgnoredBlock and
        not ComponentKind.IgnoredXref and
        not ComponentKind.IgnoredUnsupported);

    public bool HasText => Entities.Any(e => e.Kind == ComponentKind.Text);
    public bool HasLeader => Entities.Any(e => e.Kind is ComponentKind.LeaderShaft or ComponentKind.Landing);
    public bool HasArrow => Entities.Any(e => e.Kind == ComponentKind.Arrowhead);
    public bool HasBlock => Entities.Any(e => e.Kind == ComponentKind.IgnoredBlock);
    public bool HasXref => Entities.Any(e => e.Kind == ComponentKind.IgnoredXref);
}

internal static class DiagnosticColors
{
    public static short Aci(ComponentKind kind) => kind switch
    {
        ComponentKind.ExistingMLeader => 4, // Cyan
        ComponentKind.Arrowhead => 1,       // Red
        ComponentKind.LeaderShaft => 5,     // Blue
        ComponentKind.Landing => 3,         // Green
        ComponentKind.Text => 2,            // Yellow
        ComponentKind.TextFrame => 6,       // Magenta
        _ => 8                              // Gray
    };

    public static Color Color(ComponentKind kind) =>
        Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, Aci(kind));
}
