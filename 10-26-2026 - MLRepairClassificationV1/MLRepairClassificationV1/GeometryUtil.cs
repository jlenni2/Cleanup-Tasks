using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace MLRepairClassificationV1;

internal static class GeometryUtil
{
    public static Extents3d? TryGetExtents(Entity entity)
    {
        try
        {
            return entity.GeometricExtents;
        }
        catch
        {
            return null;
        }
    }

    public static double Distance2d(Point3d a, Point3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public static bool Near(Point3d a, Point3d b, double tolerance) =>
        Distance2d(a, b) <= tolerance;

    public static bool ExtentsContains2d(Extents3d outer, Extents3d inner, double tolerance)
    {
        return inner.MinPoint.X >= outer.MinPoint.X - tolerance &&
               inner.MinPoint.Y >= outer.MinPoint.Y - tolerance &&
               inner.MaxPoint.X <= outer.MaxPoint.X + tolerance &&
               inner.MaxPoint.Y <= outer.MaxPoint.Y + tolerance;
    }

    public static double DistanceToExtents2d(Point3d point, Extents3d extents)
    {
        double dx = Math.Max(Math.Max(extents.MinPoint.X - point.X, 0.0), point.X - extents.MaxPoint.X);
        double dy = Math.Max(Math.Max(extents.MinPoint.Y - point.Y, 0.0), point.Y - extents.MaxPoint.Y);
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public static double EndpointDistance(EntityInfo a, EntityInfo b)
    {
        List<Point3d> aEnds = [];
        List<Point3d> bEnds = [];

        if (a.StartPoint is { } aStart) aEnds.Add(aStart);
        if (a.EndPoint is { } aEnd) aEnds.Add(aEnd);
        if (b.StartPoint is { } bStart) bEnds.Add(bStart);
        if (b.EndPoint is { } bEnd) bEnds.Add(bEnd);

        if (aEnds.Count == 0 || bEnds.Count == 0)
        {
            return double.MaxValue;
        }

        return aEnds.Min(pa => bEnds.Min(pb => Distance2d(pa, pb)));
    }

    public static double DistanceFromEndpointToText(EntityInfo curve, EntityInfo text)
    {
        if (text.Extents is not { } textExtents)
        {
            return double.MaxValue;
        }

        double start = curve.StartPoint is { } s
            ? DistanceToExtents2d(s, textExtents)
            : double.MaxValue;
        double end = curve.EndPoint is { } e
            ? DistanceToExtents2d(e, textExtents)
            : double.MaxValue;
        return Math.Min(start, end);
    }

    public static string DescribeColor(Entity entity)
    {
        var color = entity.Color;
        return color.ColorMethod switch
        {
            Autodesk.AutoCAD.Colors.ColorMethod.ByLayer => "ByLayer",
            Autodesk.AutoCAD.Colors.ColorMethod.ByBlock => "ByBlock",
            Autodesk.AutoCAD.Colors.ColorMethod.ByAci => $"ACI {color.ColorIndex}",
            Autodesk.AutoCAD.Colors.ColorMethod.ByColor => $"RGB {color.Red},{color.Green},{color.Blue}",
            _ => color.ToString()
        };
    }
}
