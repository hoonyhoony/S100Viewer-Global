using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using S100Viewer.Global.NexoraInterop;

namespace S100Viewer.Global.App;

internal sealed record CurvedChartBuildResult(
    Model3DGroup Model,
    BitmapSource PlanarBitmap,
    int CoveragePolygonCount,
    int MaskedOutPixels,
    double BuildMilliseconds);

/// <summary>
/// SDK가 렌더한 평면 BGRA 해도를 DataCoverage 폴리곤으로 마스킹하고,
/// nxScreenToGeo 격자를 따라 단위 구(r=1.0003) 곡면 메시 위에 매핑한다.
/// </summary>
internal static class CurvedChartBuilder
{
    internal static CurvedChartBuildResult Build(
        RenderPatchData patch,
        S101ChartScene scene,
        Vector3D originOffset = default,
        double heightAboveSurface = 0.05)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int width = patch.Width;
        int height = patch.Height;

        byte[] maskedBgra = new byte[patch.BgraPixels.Length];
        Buffer.BlockCopy(patch.BgraPixels, 0, maskedBgra, 0, maskedBgra.Length);

        // 비-키(non-color-key) 커버리지 마스킹: DataCoverage 폴리곤으로 유효 해도 영역만 불투명 유지
        var coverageObjects = scene.Objects
            .Where(o => o.GeometryStatus == S101GeometryStatus.Resolved &&
                        string.Equals(o.FeatureCode, "DataCoverage", StringComparison.Ordinal))
            .ToList();

        int maskedOut = 0;
        if (coverageObjects.Count > 0)
        {
            bool[] inside = BuildCoverageMask(patch, coverageObjects);
            int totalPixels = inside.Length;
            int[] rowMasked = new int[height];
            System.Threading.Tasks.Parallel.For(0, height, y =>
            {
                int rowStart = y * width;
                int localMasked = 0;
                for (int x = 0; x < width; x++)
                {
                    int i = rowStart + x;
                    int offset = i * 4;
                    if (inside[i])
                    {
                        maskedBgra[offset + 3] = 255;
                    }
                    else
                    {
                        maskedBgra[offset] = 0;
                        maskedBgra[offset + 1] = 0;
                        maskedBgra[offset + 2] = 0;
                        maskedBgra[offset + 3] = 0;
                        localMasked++;
                    }
                }
                rowMasked[y] = localMasked;
            });
            for (int y = 0; y < height; y++)
                maskedOut += rowMasked[y];
        }

        // WPF ImageBrush의 알파 합성을 위해 Pbgra32(premultiplied)로 생성 (투명 픽셀은 이미 0,0,0,0)
        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Pbgra32,
            null,
            maskedBgra,
            width * 4);
        bitmap.Freeze();

        double surfaceRadius = 1.0 + Math.Clamp(heightAboveSurface * 0.015, 2e-7, 0.0015);
        MeshGeometry3D mesh = BuildCurvedMesh(patch, surfaceRadius, originOffset);
        var brush = new ImageBrush(bitmap)
        {
            ViewportUnits = BrushMappingMode.Absolute,
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();

        var material = new DiffuseMaterial(brush);
        material.Freeze();

        var group = new Model3DGroup();
        group.Children.Add(new GeometryModel3D(mesh, material));
        group.Freeze();
        sw.Stop();

        return new CurvedChartBuildResult(group, bitmap, coverageObjects.Count, maskedOut, sw.Elapsed.TotalMilliseconds);
    }

    private static MeshGeometry3D BuildCurvedMesh(RenderPatchData patch, double surfaceRadius, Vector3D originOffset)
    {
        int g = patch.GridSize;
        int stride = g + 1;
        var mesh = new MeshGeometry3D();

        for (int iy = 0; iy <= g; iy++)
        {
            double v = (double)iy / g;
            for (int ix = 0; ix <= g; ix++)
            {
                double u = (double)ix / g;
                GeoPoint pt = patch.GridGeoPoints[iy * stride + ix];
                Vector3D n = GlobeScene.SurfaceNormal(pt.LongitudeDegrees, pt.LatitudeDegrees);
                mesh.Positions.Add((Point3D)(n * surfaceRadius - originOffset));
                mesh.Normals.Add(n);
                mesh.TextureCoordinates.Add(new Point(u, v));
            }
        }

        for (int iy = 0; iy < g; iy++)
        {
            for (int ix = 0; ix < g; ix++)
            {
                int p00 = iy * stride + ix;
                int p10 = p00 + 1;
                int p01 = p00 + stride;
                int p11 = p01 + 1;

                mesh.TriangleIndices.Add(p00);
                mesh.TriangleIndices.Add(p01);
                mesh.TriangleIndices.Add(p11);

                mesh.TriangleIndices.Add(p00);
                mesh.TriangleIndices.Add(p11);
                mesh.TriangleIndices.Add(p10);
            }
        }

        mesh.Freeze();
        return mesh;
    }

    private static bool[] BuildCoverageMask(RenderPatchData patch, List<S101ChartObject> coverageObjects)
    {
        int width = patch.Width;
        int height = patch.Height;
        var mask = new bool[width * height];

        bool[]? localMask = null;
        foreach (S101ChartObject cov in coverageObjects)
        {
            var exteriors = new List<Point[]>();
            var interiors = new List<Point[]>();

            foreach (S101GeometryPart part in cov.Parts)
            {
                if (part.Coordinates.Count < 3)
                    continue;
                var poly = new Point[part.Coordinates.Count];
                for (int i = 0; i < part.Coordinates.Count; i++)
                {
                    poly[i] = GeoToPatchPixel(part.Coordinates[i], patch);
                }

                if (string.Equals(part.Role, "interior", StringComparison.Ordinal))
                    interiors.Add(poly);
                else
                    exteriors.Add(poly);
            }

            if (exteriors.Count == 0)
                continue;

            if (interiors.Count == 0)
            {
                foreach (Point[] ext in exteriors)
                    FillPolygon(mask, width, height, ext, value: true);
            }
            else
            {
                localMask ??= new bool[width * height];
                Array.Clear(localMask, 0, localMask.Length);
                foreach (Point[] ext in exteriors)
                    FillPolygon(localMask, width, height, ext, value: true);
                foreach (Point[] hole in interiors)
                    FillPolygon(localMask, width, height, hole, value: false);

                for (int i = 0; i < mask.Length; i++)
                {
                    if (localMask[i])
                        mask[i] = true;
                }
            }
        }

        return mask;
    }

    private static Point GeoToPatchPixel(GeoPoint geo, RenderPatchData patch)
    {
        int g = patch.GridSize;
        int stride = g + 1;

        // X축(경도) 보간 (Mercator에서 X는 경도에 선형)
        double westLon = patch.GridGeoPoints[0].LongitudeDegrees;
        double eastLon = patch.GridGeoPoints[g].LongitudeDegrees;
        double u = Math.Abs(eastLon - westLon) > 1e-12
            ? (geo.LongitudeDegrees - westLon) / (eastLon - westLon)
            : 0.5;

        // Y축(위도)은 비선형 메르카토르 격자에서 이진 탐색 후 선형 보간
        double v = 0.5;
        double topLat = patch.GridGeoPoints[0].LatitudeDegrees;
        double botLat = patch.GridGeoPoints[g * stride].LatitudeDegrees;
        if (geo.LatitudeDegrees >= topLat)
        {
            v = topLat - botLat > 1e-12
                ? -(geo.LatitudeDegrees - topLat) / (topLat - botLat)
                : 0.0;
        }
        else if (geo.LatitudeDegrees <= botLat)
        {
            v = topLat - botLat > 1e-12
                ? 1.0 + (botLat - geo.LatitudeDegrees) / (topLat - botLat)
                : 1.0;
        }
        else
        {
            for (int iy = 0; iy < g; iy++)
            {
                double lat0 = patch.GridGeoPoints[iy * stride].LatitudeDegrees;
                double lat1 = patch.GridGeoPoints[(iy + 1) * stride].LatitudeDegrees;
                if (geo.LatitudeDegrees <= lat0 && geo.LatitudeDegrees >= lat1)
                {
                    double frac = Math.Abs(lat0 - lat1) > 1e-12
                        ? (lat0 - geo.LatitudeDegrees) / (lat0 - lat1)
                        : 0.0;
                    v = (iy + frac) / g;
                    break;
                }
            }
        }

        return new Point(u * patch.Width, v * patch.Height);
    }

    private static void FillPolygon(bool[] mask, int width, int height, Point[] poly, bool value)
    {
        double minY = double.PositiveInfinity;
        double maxY = double.NegativeInfinity;
        for (int i = 0; i < poly.Length; i++)
        {
            if (poly[i].Y < minY) minY = poly[i].Y;
            if (poly[i].Y > maxY) maxY = poly[i].Y;
        }

        int yStart = Math.Max(0, (int)Math.Floor(minY));
        int yEnd = Math.Min(height - 1, (int)Math.Ceiling(maxY));
        var intersections = new List<double>(16);

        for (int y = yStart; y <= yEnd; y++)
        {
            double scanY = y + 0.5;
            intersections.Clear();

            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                double y0 = poly[j].Y;
                double y1 = poly[i].Y;
                if ((y0 > scanY) != (y1 > scanY))
                {
                    double x = poly[j].X + (scanY - y0) * (poly[i].X - poly[j].X) / (y1 - y0);
                    intersections.Add(x);
                }
            }

            if (intersections.Count < 2)
                continue;

            intersections.Sort();
            for (int k = 0; k + 1 < intersections.Count; k += 2)
            {
                int xStart = Math.Max(0, (int)Math.Ceiling(intersections[k] - 0.5));
                int xEnd = Math.Min(width - 1, (int)Math.Floor(intersections[k + 1] - 0.5));
                int rowOffset = y * width;
                for (int x = xStart; x <= xEnd; x++)
                {
                    mask[rowOffset + x] = value;
                }
            }
        }
    }
}
