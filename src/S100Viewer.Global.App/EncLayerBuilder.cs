using System.Windows.Media;
using System.Windows.Media.Media3D;
using S100Viewer.Global.NexoraInterop;

namespace S100Viewer.Global.App;

internal sealed record BuoyPickTarget(
    S101ChartObject ChartObject,
    int PartIndex,
    int PointIndex,
    GeoPoint Position);

internal sealed record EncLayerBuildResult(
    Model3DGroup Model,
    int CoastlineCount,
    int BuoyCount,
    int CoastlineVertices,
    int BuoyMarkers,
    IReadOnlyList<BuoyPickTarget> BuoyTargets);

/// <summary>
/// S-101 단순 표현: 해안선(Coastline)은 지표면 위 곡면 리본, 부표(*Buoy)는 3D 비콘 마커로 생성한다.
/// 각 부표는 dataset_id + source_feature_id + part/point 인덱스를 보관한 BuoyPickTarget으로 개별 식별한다.
/// </summary>
internal static class EncLayerBuilder
{
    private const double CoastlineRadius = 1.0006;
    private const double CoastlineHalfWidth = 0.00045;
    private const double MaxSegmentDegrees = 0.25;

    internal const double BuoyBaseRadius = 1.0007;
    internal const double BuoyApexRadius = 1.0042;
    internal const double BuoyPickRadius = 1.0020;
    private const double BuoyHalfWidth = 0.0013;

    private const double SelectionRingRadius = 1.0006;
    private const double SoundingMarkerBaseRadius = 1.0006;
    private const double SoundingMarkerApexRadius = 1.0020;

    internal static IReadOnlyList<BuoyPickTarget> BuildBuoyTargets(S101ChartScene scene)
    {
        var targets = new List<BuoyPickTarget>();
        foreach (S101ChartObject obj in scene.Buoys)
        {
            for (int partIdx = 0; partIdx < obj.Parts.Count; partIdx++)
            {
                S101GeometryPart part = obj.Parts[partIdx];
                for (int ptIdx = 0; ptIdx < part.Coordinates.Count; ptIdx++)
                {
                    targets.Add(new BuoyPickTarget(obj, partIdx, ptIdx, part.Coordinates[ptIdx]));
                }
            }
        }
        return targets;
    }

    internal static EncLayerBuildResult Build(S101ChartScene scene, Vector3D originOffset = default)
    {
        var group = new Model3DGroup();
        var coastlineMesh = new MeshGeometry3D();
        var buoyMesh = new MeshGeometry3D();
        var buoyTargets = new List<BuoyPickTarget>();

        int coastlineCount = 0;
        int coastlineVertices = 0;
        foreach (S101ChartObject obj in scene.Coastlines)
        {
            bool addedAny = false;
            foreach (S101GeometryPart part in obj.Parts)
            {
                if (part.Coordinates.Count < 2)
                    continue;
                int added = AddCurveRibbon(coastlineMesh, part.Coordinates, originOffset);
                if (added > 0)
                {
                    coastlineVertices += added;
                    addedAny = true;
                }
            }
            if (addedAny)
                coastlineCount++;
        }

        int buoyCount = 0;
        int buoyMarkers = 0;
        foreach (S101ChartObject obj in scene.Buoys)
        {
            bool addedAny = false;
            for (int partIdx = 0; partIdx < obj.Parts.Count; partIdx++)
            {
                S101GeometryPart part = obj.Parts[partIdx];
                if (part.Coordinates.Count == 0)
                    continue;
                for (int ptIdx = 0; ptIdx < part.Coordinates.Count; ptIdx++)
                {
                    GeoPoint pt = part.Coordinates[ptIdx];
                    AddBuoyMarker(buoyMesh, pt, originOffset);
                    buoyTargets.Add(new BuoyPickTarget(obj, partIdx, ptIdx, pt));
                    buoyMarkers++;
                    addedAny = true;
                }
            }
            if (addedAny)
                buoyCount++;
        }

        if (coastlineMesh.Positions.Count > 0)
        {
            coastlineMesh.Freeze();
            var coastlineMaterial = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(250, 204, 21)));
            coastlineMaterial.Freeze();
            group.Children.Add(new GeometryModel3D(coastlineMesh, coastlineMaterial));
        }

        if (buoyMesh.Positions.Count > 0)
        {
            buoyMesh.Freeze();
            var buoyMaterials = new MaterialGroup();
            buoyMaterials.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(255, 77, 79))));
            buoyMaterials.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(220, 50, 50))));
            buoyMaterials.Freeze();
            group.Children.Add(new GeometryModel3D(buoyMesh, buoyMaterials));
        }

        group.Freeze();
        return new EncLayerBuildResult(group, coastlineCount, buoyCount, coastlineVertices, buoyMarkers, buoyTargets);
    }

    internal static Model3DGroup BuildHighlightModel(
        GeoPoint? selectedBuoy,
        GeoPoint? soundingPoint,
        Vector3D originOffset = default,
        double heightAboveSurface = 0.05)
    {
        var group = new Model3DGroup();
        double scale = Math.Clamp(heightAboveSurface / 0.04, 0.0005, 2.5);
        double surfaceOffset = Math.Clamp(heightAboveSurface * 0.025, 3e-7, 0.0006);

        if (selectedBuoy is { } buoyPt)
        {
            var ringMesh = new MeshGeometry3D();
            AddSurfaceRing(ringMesh, buoyPt, 1.0 + surfaceOffset, innerWidth: 0.00055 * scale, outerWidth: 0.00085 * scale, segments: 24, originOffset);
            ringMesh.Freeze();
            var ringMaterial = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(56, 189, 248)));
            ringMaterial.Freeze();
            group.Children.Add(new GeometryModel3D(ringMesh, ringMaterial));
        }

        if (soundingPoint is { } sndPt)
        {
            var sndMesh = new MeshGeometry3D();
            AddPyramidMarker(sndMesh, sndPt, 1.0 + surfaceOffset, 1.0 + surfaceOffset + 0.0014 * scale, halfWidth: 0.00045 * scale, originOffset);
            sndMesh.Freeze();
            var sndMaterial = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(52, 211, 153)));
            sndMaterial.Freeze();
            group.Children.Add(new GeometryModel3D(sndMesh, sndMaterial));
        }

        group.Freeze();
        return group;
    }

    private static int AddCurveRibbon(MeshGeometry3D mesh, IReadOnlyList<GeoPoint> coords, Vector3D originOffset)
    {
        var points = SubdivideIfNeeded(coords);
        if (points.Count < 2)
            return 0;

        int baseIndex = mesh.Positions.Count;
        int added = 0;

        for (int i = 0; i < points.Count; i++)
        {
            Vector3D n = GlobeScene.SurfaceNormal(points[i].LongitudeDegrees, points[i].LatitudeDegrees);
            Vector3D tangent;
            if (i == 0)
            {
                tangent = GlobeScene.SurfaceNormal(points[1].LongitudeDegrees, points[1].LatitudeDegrees) - n;
            }
            else if (i == points.Count - 1)
            {
                tangent = n - GlobeScene.SurfaceNormal(points[i - 1].LongitudeDegrees, points[i - 1].LatitudeDegrees);
            }
            else
            {
                Vector3D prev = GlobeScene.SurfaceNormal(points[i - 1].LongitudeDegrees, points[i - 1].LatitudeDegrees);
                Vector3D next = GlobeScene.SurfaceNormal(points[i + 1].LongitudeDegrees, points[i + 1].LatitudeDegrees);
                tangent = next - prev;
            }

            if (tangent.LengthSquared < 1e-18)
                tangent = new Vector3D(0, 1, 0);
            else
                tangent.Normalize();

            Vector3D binormal = Vector3D.CrossProduct(n, tangent);
            if (binormal.LengthSquared < 1e-18)
                binormal = new Vector3D(1, 0, 0);
            else
                binormal.Normalize();

            Vector3D center = n * CoastlineRadius - originOffset;
            Point3D left = (Point3D)(center + binormal * CoastlineHalfWidth);
            Point3D right = (Point3D)(center - binormal * CoastlineHalfWidth);

            mesh.Positions.Add(left);
            mesh.Positions.Add(right);
            mesh.Normals.Add(n);
            mesh.Normals.Add(n);
            added += 2;
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            int l0 = baseIndex + i * 2;
            int r0 = l0 + 1;
            int l1 = l0 + 2;
            int r1 = l0 + 3;

            mesh.TriangleIndices.Add(l0);
            mesh.TriangleIndices.Add(r0);
            mesh.TriangleIndices.Add(r1);

            mesh.TriangleIndices.Add(l0);
            mesh.TriangleIndices.Add(r1);
            mesh.TriangleIndices.Add(l1);
        }

        return added;
    }

    private static List<GeoPoint> SubdivideIfNeeded(IReadOnlyList<GeoPoint> coords)
    {
        var result = new List<GeoPoint>(coords.Count) { coords[0] };
        for (int i = 1; i < coords.Count; i++)
        {
            GeoPoint a = coords[i - 1];
            GeoPoint b = coords[i];
            double dLon = b.LongitudeDegrees - a.LongitudeDegrees;
            double dLat = b.LatitudeDegrees - a.LatitudeDegrees;
            double dist = Math.Max(Math.Abs(dLon), Math.Abs(dLat));
            if (dist < 1e-9)
                continue;

            int steps = (int)Math.Ceiling(dist / MaxSegmentDegrees);
            for (int s = 1; s <= steps; s++)
            {
                double t = (double)s / steps;
                result.Add(new GeoPoint(a.LongitudeDegrees + dLon * t, a.LatitudeDegrees + dLat * t));
            }
        }
        return result;
    }

    private static void AddBuoyMarker(MeshGeometry3D mesh, GeoPoint point, Vector3D originOffset) =>
        AddPyramidMarker(mesh, point, BuoyBaseRadius, BuoyApexRadius, BuoyHalfWidth, originOffset);

    private static void AddPyramidMarker(
        MeshGeometry3D mesh,
        GeoPoint point,
        double baseRadius,
        double apexRadius,
        double halfWidth,
        Vector3D originOffset)
    {
        GetTangentBasis(point, out Vector3D n, out Vector3D u, out Vector3D v);

        Vector3D baseCenter = n * baseRadius - originOffset;
        Point3D p0 = (Point3D)(baseCenter + u * halfWidth + v * halfWidth);
        Point3D p1 = (Point3D)(baseCenter - u * halfWidth + v * halfWidth);
        Point3D p2 = (Point3D)(baseCenter - u * halfWidth - v * halfWidth);
        Point3D p3 = (Point3D)(baseCenter + u * halfWidth - v * halfWidth);
        Point3D apex = (Point3D)(n * apexRadius - originOffset);

        AddTriangle(mesh, p0, p1, apex, v);
        AddTriangle(mesh, p1, p2, apex, -u);
        AddTriangle(mesh, p2, p3, apex, -v);
        AddTriangle(mesh, p3, p0, apex, u);
    }

    private static void AddSurfaceRing(
        MeshGeometry3D mesh,
        GeoPoint point,
        double radius,
        double innerWidth,
        double outerWidth,
        int segments,
        Vector3D originOffset)
    {
        GetTangentBasis(point, out Vector3D n, out Vector3D u, out Vector3D v);
        Vector3D center = n * radius - originOffset;
        int baseIndex = mesh.Positions.Count;

        for (int i = 0; i <= segments; i++)
        {
            double angle = 2.0 * Math.PI * i / segments;
            Vector3D radialDir = u * Math.Cos(angle) + v * Math.Sin(angle);
            mesh.Positions.Add((Point3D)(center + radialDir * innerWidth));
            mesh.Positions.Add((Point3D)(center + radialDir * outerWidth));
            mesh.Normals.Add(n);
            mesh.Normals.Add(n);
        }

        for (int i = 0; i < segments; i++)
        {
            int i0 = baseIndex + i * 2;
            int o0 = i0 + 1;
            int i1 = i0 + 2;
            int o1 = i0 + 3;

            mesh.TriangleIndices.Add(i0);
            mesh.TriangleIndices.Add(o0);
            mesh.TriangleIndices.Add(o1);

            mesh.TriangleIndices.Add(i0);
            mesh.TriangleIndices.Add(o1);
            mesh.TriangleIndices.Add(i1);
        }
    }

    private static void GetTangentBasis(GeoPoint point, out Vector3D n, out Vector3D u, out Vector3D v)
    {
        n = GlobeScene.SurfaceNormal(point.LongitudeDegrees, point.LatitudeDegrees);
        Vector3D reference = Math.Abs(n.Y) > 0.99 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
        u = Vector3D.CrossProduct(reference, n);
        u.Normalize();
        v = Vector3D.CrossProduct(n, u);
        v.Normalize();
    }

    private static void AddTriangle(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Vector3D normal)
    {
        int idx = mesh.Positions.Count;
        mesh.Positions.Add(a);
        mesh.Positions.Add(b);
        mesh.Positions.Add(c);
        mesh.Normals.Add(normal);
        mesh.Normals.Add(normal);
        mesh.Normals.Add(normal);
        mesh.TriangleIndices.Add(idx);
        mesh.TriangleIndices.Add(idx + 1);
        mesh.TriangleIndices.Add(idx + 2);
    }
}
