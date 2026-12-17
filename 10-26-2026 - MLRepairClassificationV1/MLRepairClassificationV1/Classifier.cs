using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace MLRepairClassificationV1;

internal sealed class Classifier
{
    private readonly Transaction _transaction;

    public Classifier(Transaction transaction)
    {
        _transaction = transaction;
    }

    public AnalysisResult Analyze(IEnumerable<ObjectId> ids)
    {
        var result = new AnalysisResult();

        foreach (ObjectId id in ids.Distinct())
        {
            if (!id.IsValid || id.IsErased)
            {
                continue;
            }

            if (_transaction.GetObject(id, OpenMode.ForRead, false) is not Entity entity)
            {
                continue;
            }

            result.Entities.Add(ReadEntity(entity));
        }

        DetermineScale(result);
        ClassifyImmediateTypes(result);
        DetectFrames(result);
        DetectLineTriangles(result);
        DetectArrowCandidates(result);
        ClassifyLeaderGeometry(result);
        FinalizeUnknowns(result);
        CalculateVotes(result);
        CalculateOutcome(result);

        return result;
    }

    private EntityInfo ReadEntity(Entity entity)
    {
        var info = new EntityInfo
        {
            Id = entity.ObjectId,
            Handle = entity.Handle.ToString(),
            DxfName = entity.GetRXClass().DxfName,
            Layer = entity.Layer,
            ColorDescription = GeometryUtil.DescribeColor(entity),
            Extents = GeometryUtil.TryGetExtents(entity)
        };

        switch (entity)
        {
            case DBText text:
                info.TextHeight = text.Height;
                break;

            case MText mtext:
                info.TextHeight = mtext.TextHeight;
                break;

            case Line line:
                info.StartPoint = line.StartPoint;
                info.EndPoint = line.EndPoint;
                info.Length = line.Length;
                info.Vertices.Add(line.StartPoint);
                info.Vertices.Add(line.EndPoint);
                break;

            case Polyline polyline:
                info.IsClosed = polyline.Closed;
                info.Length = polyline.Length;
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                {
                    info.Vertices.Add(polyline.GetPoint3dAt(i));
                }
                if (polyline.NumberOfVertices > 0)
                {
                    info.StartPoint = polyline.StartPoint;
                    info.EndPoint = polyline.EndPoint;
                }
                break;

            case Polyline2d polyline2d:
                ReadCurveEndpoints(polyline2d, info);
                info.IsClosed = polyline2d.Closed;
                break;

            case Polyline3d polyline3d:
                ReadCurveEndpoints(polyline3d, info);
                info.IsClosed = polyline3d.Closed;
                break;

            case Curve curve:
                ReadCurveEndpoints(curve, info);
                break;
        }

        return info;
    }

    private static void ReadCurveEndpoints(Curve curve, EntityInfo info)
    {
        try
        {
            info.StartPoint = curve.StartPoint;
            info.EndPoint = curve.EndPoint;
            info.Length = curve.GetDistanceAtParameter(curve.EndParam) -
                          curve.GetDistanceAtParameter(curve.StartParam);
            info.Vertices.Add(curve.StartPoint);
            info.Vertices.Add(curve.EndPoint);
        }
        catch
        {
            // Some proxy/degenerate curves do not expose valid endpoints.
        }
    }

    private static void DetermineScale(AnalysisResult result)
    {
        EntityInfo? referenceText = result.Entities
            .FirstOrDefault(e => e.TextHeight > 1e-9);

        if (referenceText is not null)
        {
            result.ReferenceTextHeight = referenceText.TextHeight;
        }
        else
        {
            List<double> sizes = result.Entities
                .Select(e => e.ExtentDiagonal)
                .Where(x => x > 1e-9)
                .OrderBy(x => x)
                .ToList();
            result.ReferenceTextHeight = sizes.Count > 0
                ? Math.Max(sizes[sizes.Count / 2] * 0.1, 0.01)
                : 1.0;
        }

        result.ConnectionTolerance = Math.Max(result.ReferenceTextHeight * 0.25, 1e-4);
    }

    private void ClassifyImmediateTypes(AnalysisResult result)
    {
        foreach (EntityInfo info in result.Entities)
        {
            DBObject? obj = _transaction.GetObject(info.Id, OpenMode.ForRead, false);
            switch (obj)
            {
                case DBText:
                case MText:
                    Set(info, ComponentKind.Text, 1.0, "Native Text/MText content object.");
                    break;

                case MLeader:
                    Set(info, ComponentKind.ExistingMLeader, 1.0, "Native MLeader object.");
                    break;

                case BlockReference block:
                    bool isXref = IsXref(block);
                    Set(info,
                        isXref ? ComponentKind.IgnoredXref : ComponentKind.IgnoredBlock,
                        1.0,
                        isXref
                            ? "Xref reference recorded and ignored."
                            : "Block reference recorded and ignored; definition was not traversed.");
                    break;
            }
        }
    }

    private bool IsXref(BlockReference block)
    {
        try
        {
            var definition = (BlockTableRecord)_transaction.GetObject(
                block.BlockTableRecord,
                OpenMode.ForRead,
                false);
            return definition.IsFromExternalReference || definition.IsFromOverlayReference;
        }
        catch
        {
            return false;
        }
    }

    private static void DetectFrames(AnalysisResult result)
    {
        List<EntityInfo> texts = result.Entities.Where(e => e.Kind == ComponentKind.Text).ToList();

        foreach (EntityInfo candidate in result.Entities.Where(IsClosedPolylineCandidate))
        {
            if (candidate.Extents is not { } candidateExtents)
            {
                continue;
            }

            EntityInfo? enclosed = texts.FirstOrDefault(text =>
                text.Extents is { } textExtents &&
                GeometryUtil.ExtentsContains2d(candidateExtents, textExtents, result.ConnectionTolerance));

            if (enclosed is not null && candidate.Vertices.Count >= 4)
            {
                Set(candidate, ComponentKind.TextFrame, 0.95,
                    $"Closed polyline encloses text {enclosed.Handle}.");
            }
        }

        // Four-line and incomplete frames are intentionally deferred until a
        // later iteration; V1 reports their members as line candidates.
    }

    private static bool IsClosedPolylineCandidate(EntityInfo info) =>
        info.Kind == ComponentKind.Unknown &&
        info.DxfName is "LWPOLYLINE" or "POLYLINE" &&
        info.IsClosed;

    private static void DetectLineTriangles(AnalysisResult result)
    {
        List<EntityInfo> lines = result.Entities
            .Where(e => e.Kind == ComponentKind.Unknown && e.DxfName == "LINE")
            .ToList();

        for (int i = 0; i < lines.Count - 2; i++)
        {
            for (int j = i + 1; j < lines.Count - 1; j++)
            {
                for (int k = j + 1; k < lines.Count; k++)
                {
                    EntityInfo[] group = [lines[i], lines[j], lines[k]];
                    if (!FormsClosedThreeEdgeLoop(group, result.ConnectionTolerance))
                    {
                        continue;
                    }

                    double triangleScale = Math.Max(
                        group.Max(member => member.ExtentDiagonal),
                        result.ReferenceTextHeight * 0.25);
                    bool adjacentToOutsideCurve = lines
                        .Except(group)
                        .Any(outside => group.Any(member =>
                            GeometryUtil.EndpointDistance(member, outside) <=
                            Math.Max(result.ConnectionTolerance, triangleScale * 0.75)));

                    if (!adjacentToOutsideCurve)
                    {
                        continue;
                    }

                    foreach (EntityInfo member in group)
                    {
                        Set(member, ComponentKind.Arrowhead, 0.86,
                            "Three connected lines form a closed triangle adjacent to other linework.");
                    }
                }
            }
        }
    }

    private static bool FormsClosedThreeEdgeLoop(EntityInfo[] group, double tolerance)
    {
        foreach (EntityInfo line in group)
        {
            int connections = group
                .Where(other => other != line)
                .Count(other => GeometryUtil.EndpointDistance(line, other) <= tolerance);

            if (connections != 2)
            {
                return false;
            }
        }

        Point3d[] centers = group.Select(g => g.Center).ToArray();
        double area2 = Math.Abs(
            centers[0].X * (centers[1].Y - centers[2].Y) +
            centers[1].X * (centers[2].Y - centers[0].Y) +
            centers[2].X * (centers[0].Y - centers[1].Y));
        return area2 > tolerance * tolerance * 0.05;
    }

    private static void DetectArrowCandidates(AnalysisResult result)
    {
        List<EntityInfo> curveCandidates = result.Entities
            .Where(IsPotentialLeaderCurve)
            .ToList();

        foreach (EntityInfo candidate in result.Entities.Where(e => e.Kind == ComponentKind.Unknown))
        {
            bool shapeCandidate = false;
            double baseConfidence = 0.0;
            string shapeReason = string.Empty;

            if (candidate.DxfName == "SOLID")
            {
                shapeCandidate = true;
                baseConfidence = 0.90;
                shapeReason = "Solid entity";
            }
            else if (candidate.DxfName == "HATCH")
            {
                shapeCandidate = true;
                baseConfidence = 0.68;
                shapeReason = "Hatch entity";
            }
            else if (candidate.DxfName is "LWPOLYLINE" or "POLYLINE" &&
                     candidate.IsClosed && candidate.Vertices.Count == 3)
            {
                shapeCandidate = true;
                baseConfidence = 0.94;
                shapeReason = "Closed three-vertex polyline";
            }

            if (!shapeCandidate)
            {
                continue;
            }

            EntityInfo? adjacent = FindAdjacentCurve(candidate, curveCandidates, result);
            if (adjacent is null)
            {
                candidate.Confidence = Math.Min(baseConfidence, 0.40);
                candidate.Reason = $"{shapeReason}, but no adjacent line/polyline/spline was found.";
                continue;
            }

            Set(candidate, ComponentKind.Arrowhead, baseConfidence,
                $"{shapeReason} adjacent to curve {adjacent.Handle}.");
        }
    }

    private static EntityInfo? FindAdjacentCurve(
        EntityInfo arrow,
        IEnumerable<EntityInfo> curves,
        AnalysisResult result)
    {
        double arrowScale = Math.Max(arrow.ExtentDiagonal, result.ReferenceTextHeight * 0.25);
        double tolerance = Math.Max(result.ConnectionTolerance, arrowScale * 1.25);

        return curves
            .Select(curve => new
            {
                Curve = curve,
                Distance = Math.Min(
                    curve.StartPoint is { } s ? GeometryUtil.Distance2d(arrow.Center, s) : double.MaxValue,
                    curve.EndPoint is { } e ? GeometryUtil.Distance2d(arrow.Center, e) : double.MaxValue)
            })
            .Where(x => x.Distance <= tolerance)
            .OrderBy(x => x.Distance)
            .Select(x => x.Curve)
            .FirstOrDefault();
    }

    private static bool IsPotentialLeaderCurve(EntityInfo info)
    {
        if (info.Kind != ComponentKind.Unknown)
        {
            return false;
        }

        return info.DxfName is "LINE" or "LWPOLYLINE" or "POLYLINE" or "SPLINE";
    }

    private static void ClassifyLeaderGeometry(AnalysisResult result)
    {
        List<EntityInfo> texts = result.Entities.Where(e => e.Kind == ComponentKind.Text).ToList();
        List<EntityInfo> curves = result.Entities.Where(IsPotentialLeaderCurve).ToList();

        foreach (EntityInfo curve in curves)
        {
            EntityInfo? nearestText = texts
                .Select(text => new
                {
                    Text = text,
                    Distance = GeometryUtil.DistanceFromEndpointToText(curve, text)
                })
                .OrderBy(x => x.Distance)
                .FirstOrDefault()?.Text;

            double textDistance = nearestText is null
                ? double.MaxValue
                : GeometryUtil.DistanceFromEndpointToText(curve, nearestText);

            List<EntityInfo> connected = curves
                .Where(other => other != curve)
                .Where(other => GeometryUtil.EndpointDistance(curve, other) <= result.ConnectionTolerance)
                .ToList();

            bool isPolylinePath = curve.DxfName is "LWPOLYLINE" or "POLYLINE" &&
                                  !curve.IsClosed &&
                                  curve.Vertices.Count >= 2;

            if (textDistance <= result.ReferenceTextHeight * 1.5 && connected.Count > 0)
            {
                double longestConnected = connected.Max(c => c.Length);
                if (curve.Length <= longestConnected * 0.75)
                {
                    Set(curve, ComponentKind.Landing, 0.91,
                        $"Short segment connects to another curve and terminates near text {nearestText!.Handle}.");
                    continue;
                }
            }

            if (isPolylinePath && textDistance <= result.ReferenceTextHeight * 2.0)
            {
                Set(curve, ComponentKind.LeaderShaft, 0.94,
                    $"Open multi-vertex polyline terminates near text {nearestText!.Handle}.");
                continue;
            }

            bool nearArrow = result.Entities
                .Where(e => e.Kind == ComponentKind.Arrowhead)
                .Any(arrow =>
                {
                    double tolerance = Math.Max(
                        result.ConnectionTolerance,
                        Math.Max(arrow.ExtentDiagonal, result.ReferenceTextHeight * 0.25) * 1.25);
                    return (curve.StartPoint is { } s && GeometryUtil.Distance2d(s, arrow.Center) <= tolerance) ||
                           (curve.EndPoint is { } e && GeometryUtil.Distance2d(e, arrow.Center) <= tolerance);
                });

            if (nearArrow || connected.Count > 0 || textDistance <= result.ReferenceTextHeight * 2.0)
            {
                double confidence = nearArrow ? 0.93 : connected.Count > 0 ? 0.82 : 0.72;
                string reason = nearArrow
                    ? "Curve endpoint is adjacent to a detected arrowhead."
                    : connected.Count > 0
                        ? "Curve is endpoint-connected to another selected leader candidate."
                        : $"Curve endpoint terminates near text {nearestText!.Handle}.";
                Set(curve, ComponentKind.LeaderShaft, confidence, reason);
            }
        }
    }

    private static void FinalizeUnknowns(AnalysisResult result)
    {
        foreach (EntityInfo info in result.Entities.Where(e => e.Kind == ComponentKind.Unknown))
        {
            Set(info, ComponentKind.IgnoredUnsupported,
                Math.Max(info.Confidence, 0.25),
                info.Reason == "Not yet classified."
                    ? "Object did not satisfy a V1 classification rule."
                    : info.Reason);
        }
    }

    private static void CalculateVotes(AnalysisResult result)
    {
        List<List<EntityInfo>> components = BuildSemanticComponents(result);
        string? textLayer = result.Entities.FirstOrDefault(e => e.Kind == ComponentKind.Text)?.Layer;
        string? textColor = result.Entities.FirstOrDefault(e => e.Kind == ComponentKind.Text)?.ColorDescription;

        result.LayerVote = ResolveSemanticVote(components, e => e.Layer, textLayer);
        result.ColorVote = ResolveSemanticVote(components, e => e.ColorDescription, textColor);
    }

    private static List<List<EntityInfo>> BuildSemanticComponents(AnalysisResult result)
    {
        var components = new List<List<EntityInfo>>();
        var candidates = result.Classified.ToList();
        var visited = new HashSet<ObjectId>();

        foreach (EntityInfo seed in candidates)
        {
            if (!visited.Add(seed.Id))
            {
                continue;
            }

            var group = new List<EntityInfo> { seed };
            var queue = new Queue<EntityInfo>();
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                EntityInfo current = queue.Dequeue();
                foreach (EntityInfo other in candidates)
                {
                    if (visited.Contains(other.Id) || !CanShareSemanticComponent(current, other))
                    {
                        continue;
                    }

                    double proximity = GeometryUtil.EndpointDistance(current, other);
                    double tolerance = Math.Max(
                        result.ConnectionTolerance,
                        Math.Max(current.ExtentDiagonal, other.ExtentDiagonal) * 0.75);
                    if (proximity <= tolerance)
                    {
                        visited.Add(other.Id);
                        group.Add(other);
                        queue.Enqueue(other);
                    }
                }
            }

            components.Add(group);
        }

        return components;
    }

    private static bool CanShareSemanticComponent(EntityInfo a, EntityInfo b)
    {
        bool aLeader = a.Kind is ComponentKind.LeaderShaft or ComponentKind.Landing;
        bool bLeader = b.Kind is ComponentKind.LeaderShaft or ComponentKind.Landing;
        return (aLeader && bLeader) ||
               (a.Kind == ComponentKind.Arrowhead && b.Kind == ComponentKind.Arrowhead);
    }

    private static string ResolveSemanticVote(
        IReadOnlyCollection<List<EntityInfo>> components,
        Func<EntityInfo, string> selector,
        string? textValue)
    {
        if (components.Count == 0)
        {
            return "<none>";
        }

        List<string> componentValues = components
            .Select(component => component
                .GroupBy(selector, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .First().Key)
            .ToList();

        var grouped = componentValues
            .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Select(group => new { Value = group.Key, Count = group.Count() })
            .OrderByDescending(x => x.Count)
            .ToList();

        int maximum = grouped[0].Count;
        List<string> tied = grouped
            .Where(x => x.Count == maximum)
            .Select(x => x.Value)
            .ToList();

        if (tied.Count == 1)
        {
            return tied[0];
        }

        if (!string.IsNullOrWhiteSpace(textValue) &&
            tied.Contains(textValue, StringComparer.OrdinalIgnoreCase))
        {
            return textValue + " (text tie-breaker)";
        }

        return tied.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).First() + " (stable tie-breaker)";
    }

    private static void CalculateOutcome(AnalysisResult result)
    {
        List<EntityInfo> required = result.Entities
            .Where(e => e.Kind is ComponentKind.Text or ComponentKind.LeaderShaft or ComponentKind.Arrowhead)
            .ToList();

        result.AssociationConfidence = required.Count == 0
            ? 0.0
            : required.Average(e => e.Confidence);

        bool hasFrame = result.Entities.Any(e => e.Kind == ComponentKind.TextFrame);
        if (result.HasText && result.HasLeader && result.HasArrow)
        {
            result.ReconstructionTier = hasFrame
                ? "A — full core geometry plus text frame"
                : "C — core text, leader, and arrow geometry";
        }
        else if (result.HasText && result.HasLeader)
        {
            result.ReconstructionTier = "D — text and leader found; arrow is unresolved";
        }
        else
        {
            result.ReconstructionTier = "E — insufficient components";
        }
    }

    private static void Set(EntityInfo info, ComponentKind kind, double confidence, string reason)
    {
        info.Kind = kind;
        info.Confidence = Math.Clamp(confidence, 0.0, 1.0);
        info.Reason = reason;
    }
}
