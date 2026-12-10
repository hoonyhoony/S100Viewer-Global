using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace S100Viewer.Global.App;

internal readonly record struct VisibleSurfaceBounds(
    double WestLongitudeDegrees,
    double SouthLatitudeDegrees,
    double EastLongitudeDegrees,
    double NorthLatitudeDegrees,
    bool CrossesAntimeridian,
    bool NearPole,
    bool IsGlobalOverview,
    double TargetGroundMetersPerPixel,
    int ScaleBand)
{
    public bool Contains(VisibleSurfaceBounds inner) =>
        !CrossesAntimeridian && !inner.CrossesAntimeridian &&
        inner.WestLongitudeDegrees >= WestLongitudeDegrees &&
        inner.EastLongitudeDegrees <= EastLongitudeDegrees &&
        inner.SouthLatitudeDegrees >= SouthLatitudeDegrees &&
        inner.NorthLatitudeDegrees <= NorthLatitudeDegrees;

    public VisibleSurfaceBounds Expand(double marginFraction)
    {
        double lonSpan = Math.Max(1e-5, EastLongitudeDegrees - WestLongitudeDegrees);
        double latSpan = Math.Max(1e-5, NorthLatitudeDegrees - SouthLatitudeDegrees);
        double w = Math.Max(-180.0, WestLongitudeDegrees - lonSpan * marginFraction);
        double e = Math.Min(180.0, EastLongitudeDegrees + lonSpan * marginFraction);
        double s = Math.Max(-89.9, SouthLatitudeDegrees - latSpan * marginFraction);
        double n = Math.Min(89.9, NorthLatitudeDegrees + latSpan * marginFraction);
        return this with
        {
            WestLongitudeDegrees = w,
            SouthLatitudeDegrees = s,
            EastLongitudeDegrees = e,
            NorthLatitudeDegrees = n,
        };
    }
}

// 카메라와 표면을 분리해 ENC 레이어와 클릭 역변환이 같은 지리 기준을 쓰게 한다.
internal sealed class GlobeScene
{
    internal const string DefaultTexturePackUri = "pack://application:,,,/Assets/world.200408.3x21600x10800.jpg";
    internal const string FallbackTexturePackUri = "pack://application:,,,/Assets/world.200407.3x5400x2700.jpg";
    internal const double MinimumTiltDegrees = 0.0;
    internal const double MaximumTiltDegrees = 65.0;
    internal const double EarthRadiusMeters = 6_378_137.0;

    private readonly GlobeViewSettings _initial;
    private const double ToRadians = Math.PI / 180;

    private Vector3D _cameraWorldPosition;
    private Vector3D _currentOriginOffset;
    private Vector3D _chartBuildOrigin;
    private Vector3D _encBuildOrigin;
    private Vector3D _selectionBuildOrigin;

    internal double Longitude { get; private set; }
    internal double Latitude { get; private set; }
    internal double Distance { get; private set; }
    internal double TiltDegrees { get; private set; }
    internal Vector3D CurrentOriginOffset => _currentOriginOffset;
    internal Point3D CameraWorldPosition => (Point3D)_cameraWorldPosition;
    internal double HeightAboveSurface => Distance - 1.0;

    internal PerspectiveCamera Camera { get; } = new()
    {
        FieldOfView = 44,
        NearPlaneDistance = 0.002,
        FarPlaneDistance = 30,
    };
    internal ModelVisual3D Visual { get; }
    internal ModelVisual3D ChartVisual { get; } = new();
    internal ModelVisual3D EncVisual { get; } = new();
    internal ModelVisual3D SelectionVisual { get; } = new();
    internal int TextureWidth { get; private set; }
    internal int TextureHeight { get; private set; }
    internal string TextureSourceName { get; private set; } = "";
    internal double TextureDecodeMilliseconds { get; private set; }
    internal bool UsedFallbackTexture { get; private set; }
    internal string? TextureFallbackReason { get; private set; }

    private readonly GeometryModel3D _earthModel;
    private readonly bool _deferredHiResPending;
    private bool _hiResUpgraded;

    internal GlobeScene(GlobeViewSettings initial, string? texturePackUri = null, bool deferHiResTexture = false)
    {
        _initial = initial;
        string requestedUri = texturePackUri ?? (deferHiResTexture ? FallbackTexturePackUri : DefaultTexturePackUri);
        _deferredHiResPending = texturePackUri is null && deferHiResTexture;
        BitmapImage texture;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            texture = LoadTexture(requestedUri);
        }
        catch (Exception ex) when (texturePackUri is null && ex is OutOfMemoryException or System.IO.IOException or InvalidOperationException or NotSupportedException)
        {
            UsedFallbackTexture = true;
            TextureFallbackReason = ex.Message;
            watch.Restart();
            texture = LoadTexture(FallbackTexturePackUri);
        }
        watch.Stop();

        TextureWidth = texture.PixelWidth;
        TextureHeight = texture.PixelHeight;
        TextureSourceName = System.IO.Path.GetFileName(texture.UriSource.LocalPath);
        TextureDecodeMilliseconds = watch.Elapsed.TotalMilliseconds;

        var brush = new ImageBrush(texture);
        brush.Freeze();
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        _earthModel = new GeometryModel3D(CreateSurface(), material);
        var models = new Model3DGroup();
        models.Children.Add(new AmbientLight(Color.FromRgb(158, 168, 184)));
        models.Children.Add(new DirectionalLight(Color.FromRgb(165, 162, 150), new Vector3D(-1, -1, -1)));
        models.Children.Add(_earthModel);
        Visual = new ModelVisual3D { Content = models };
        Reset();
    }

    internal async Task<bool> UpgradeToHighResTextureAsync()
    {
        if (!_deferredHiResPending || _hiResUpgraded)
            return false;
        _hiResUpgraded = true;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            BitmapImage hiRes = await Task.Run(() => LoadTexture(DefaultTexturePackUri));
            watch.Stop();

            var brush = new ImageBrush(hiRes);
            brush.Freeze();
            var material = new DiffuseMaterial(brush);
            material.Freeze();
            _earthModel.Material = material;
            TextureWidth = hiRes.PixelWidth;
            TextureHeight = hiRes.PixelHeight;
            TextureSourceName = System.IO.Path.GetFileName(hiRes.UriSource.LocalPath);
            TextureDecodeMilliseconds = watch.Elapsed.TotalMilliseconds;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static BitmapImage LoadTexture(string uri)
    {
        var texture = new BitmapImage();
        texture.BeginInit();
        texture.UriSource = new Uri(uri, UriKind.Absolute);
        texture.CacheOption = BitmapCacheOption.OnLoad;
        texture.EndInit();
        texture.Freeze();
        return texture;
    }

    internal void SetChartContent(Model3D? content, Vector3D buildOrigin)
    {
        _chartBuildOrigin = buildOrigin;
        ChartVisual.Content = content;
        ChartVisual.Transform = content is null ? Transform3D.Identity : new TranslateTransform3D(_chartBuildOrigin - _currentOriginOffset);
    }

    internal void SetEncContent(Model3D? content, Vector3D buildOrigin)
    {
        _encBuildOrigin = buildOrigin;
        EncVisual.Content = content;
        EncVisual.Transform = content is null ? Transform3D.Identity : new TranslateTransform3D(_encBuildOrigin - _currentOriginOffset);
    }

    internal void SetSelectionContent(Model3D? content, Vector3D buildOrigin)
    {
        _selectionBuildOrigin = buildOrigin;
        SelectionVisual.Content = content;
        SelectionVisual.Transform = content is null ? Transform3D.Identity : new TranslateTransform3D(_selectionBuildOrigin - _currentOriginOffset);
    }

    internal void Reset()
    {
        Longitude = _initial.Longitude;
        Latitude = _initial.Latitude;
        Distance = _initial.Distance;
        TiltDegrees = 0.0;
        UpdateCamera();
    }

    internal void FocusOn(double longitudeDegrees, double latitudeDegrees, double distance, double? tiltDegrees = null)
    {
        Longitude = Math.IEEERemainder(longitudeDegrees, 360);
        Latitude = Math.Clamp(latitudeDegrees, -GlobeViewSettings.LatitudeLimit, GlobeViewSettings.LatitudeLimit);
        Distance = Math.Clamp(distance, GlobeViewSettings.MinimumDistance, GlobeViewSettings.MaximumDistance);
        if (tiltDegrees.HasValue)
            TiltDegrees = Math.Clamp(tiltDegrees.Value, MinimumTiltDegrees, MaximumTiltDegrees);
        UpdateCamera();
    }

    internal void SetTilt(double tiltDegrees)
    {
        TiltDegrees = Math.Clamp(tiltDegrees, MinimumTiltDegrees, MaximumTiltDegrees);
        UpdateCamera();
    }

    internal void AdjustTilt(double deltaDegrees) => SetTilt(TiltDegrees + deltaDegrees);

    internal void Orbit(double horizontal, double vertical)
    {
        double degreesPerDip = 0.28 * (Distance - 1) / (GlobalSettings.Defaults.Viewer.Distance - 1);
        Longitude = Math.IEEERemainder(Longitude - horizontal * degreesPerDip, 360);
        Latitude = Math.Clamp(Latitude + vertical * degreesPerDip, -GlobeViewSettings.LatitudeLimit, GlobeViewSettings.LatitudeLimit);
        UpdateCamera();
    }

    internal double DistanceForScale(double scaleDenominator, double viewportWidth, double viewportHeight)
    {
        double w = viewportWidth > 1 ? viewportWidth : 1200.0;
        double metersPerDip = Math.Max(100.0, scaleDenominator) * 0.0002645833333333333;
        double tanHalfFovX = Math.Tan(Camera.FieldOfView * 0.5 * ToRadians);
        double heightAbove = (metersPerDip * w) / (2.0 * tanHalfFovX * EarthRadiusMeters);
        return Math.Clamp(1.0 + heightAbove, GlobeViewSettings.MinimumDistance, GlobeViewSettings.MaximumDistance);
    }

    internal void FocusOnScale(double longitudeDegrees, double latitudeDegrees, double scaleDenominator, double viewportWidth, double viewportHeight, double? tiltDegrees = null)
    {
        double dist = DistanceForScale(scaleDenominator, viewportWidth, viewportHeight);
        FocusOn(longitudeDegrees, latitudeDegrees, dist, tiltDegrees);
    }

    internal void Zoom(int delta)
    {
        // S100Viewer 휠 1눈금(120) 배율 1.25x와 동일 기준
        Distance = Math.Clamp(1 + (Distance - 1) * Math.Pow(0.8, delta / 120.0), GlobeViewSettings.MinimumDistance, GlobeViewSettings.MaximumDistance);
        UpdateCamera();
    }

    internal void ZoomAt(int delta, Point cursorDip, double viewportWidth, double viewportHeight)
    {
        bool hadAnchor = TryPickSurfaceGeo(cursorDip, viewportWidth, viewportHeight, out double anchorLon, out double anchorLat);
        Zoom(delta);
        if (!hadAnchor)
            return;

        if (TryPickSurfaceGeo(cursorDip, viewportWidth, viewportHeight, out double afterLon, out double afterLat))
        {
            double dLon = Math.IEEERemainder(anchorLon - afterLon, 360.0);
            double dLat = anchorLat - afterLat;
            Longitude = Math.IEEERemainder(Longitude + dLon, 360.0);
            Latitude = Math.Clamp(Latitude + dLat, -GlobeViewSettings.LatitudeLimit, GlobeViewSettings.LatitudeLimit);
            UpdateCamera();
        }
    }

    internal (double MetersPerDipX, double ScaleX, double MetersPerDipY, double ScaleY) ComputeCenterHorizontalAndVerticalScale(
        double viewportWidth,
        double viewportHeight)
    {
        if (viewportWidth <= 0 || viewportHeight <= 0)
            return (0, 0, 0, 0);

        double cx = viewportWidth * 0.5;
        double cy = viewportHeight * 0.5;
        if (TryPickSurfaceGeo(new Point(cx, cy), viewportWidth, viewportHeight, out double lon0, out double lat0) &&
            TryPickSurfaceGeo(new Point(cx + 1.0, cy), viewportWidth, viewportHeight, out double lonX, out double latX) &&
            TryPickSurfaceGeo(new Point(cx, cy + 1.0), viewportWidth, viewportHeight, out double lonY, out double latY))
        {
            Vector3D n0 = SurfaceNormal(lon0, lat0);
            double mppX = EarthRadiusMeters * (SurfaceNormal(lonX, latX) - n0).Length;
            double mppY = EarthRadiusMeters * (SurfaceNormal(lonY, latY) - n0).Length;
            return (mppX, mppX / 0.0002645833333333333, mppY, mppY / 0.0002645833333333333);
        }

        double fovYRad = 2.0 * Math.Atan(Math.Tan(Camera.FieldOfView * 0.5 * ToRadians) * (viewportHeight / viewportWidth));
        double fallbackMeters = (2.0 * (Distance - 1.0) * Math.Tan(fovYRad * 0.5) * EarthRadiusMeters) / Math.Max(1.0, viewportHeight);
        double fallbackScale = fallbackMeters / 0.0002645833333333333;
        return (fallbackMeters, fallbackScale, fallbackMeters, fallbackScale);
    }

    internal (double GroundMetersPerPixel96Dip, double NominalScaleDenominator) ComputeCenterGroundScale(
        double viewportWidth,
        double viewportHeight)
    {
        var (mppX, scaleX, mppY, scaleY) = ComputeCenterHorizontalAndVerticalScale(viewportWidth, viewportHeight);
        return (mppX > 0 ? mppX : mppY, scaleX > 0 ? scaleX : scaleY);
    }

    private void UpdateCamera()
    {
        Vector3D targetNormal = SurfaceNormal(Longitude, Latitude);
        double heightAboveSurface = Distance - 1.0;

        Vector3D east = Vector3D.CrossProduct(new Vector3D(0, 1, 0), targetNormal);
        if (east.LengthSquared < 1e-12)
            east = new Vector3D(1, 0, 0);
        else
            east.Normalize();

        Vector3D north = Vector3D.CrossProduct(targetNormal, east);
        north.Normalize();

        double tiltRad = TiltDegrees * ToRadians;
        double cosTilt = Math.Cos(tiltRad);
        double sinTilt = Math.Sin(tiltRad);

        // 0도: 지표 수직 내려다보기(-targetNormal), >0도: 남쪽에서 북쪽 지표 목표점을 비스듬히 조망
        Vector3D offsetDirection = targetNormal * cosTilt - north * sinTilt;
        _currentOriginOffset = targetNormal;
        _cameraWorldPosition = targetNormal + offsetDirection * heightAboveSurface;

        // 근거리 확대(1:100)에서 float32 정밀도를 유지하기 위해 목표점 기준 로컬 원점을 사용한다.
        Camera.Position = (Point3D)(offsetDirection * heightAboveSurface);
        Camera.LookDirection = -offsetDirection;
        Camera.UpDirection = targetNormal * sinTilt + north * cosTilt;
        Camera.NearPlaneDistance = Math.Clamp(heightAboveSurface * 0.04, 1e-7, 0.002);
        Camera.FarPlaneDistance = Math.Clamp(heightAboveSurface * 250.0 + 3.0, 0.05, 30.0);

        Visual.Transform = new TranslateTransform3D(-_currentOriginOffset);
        if (ChartVisual.Content is not null)
            ChartVisual.Transform = new TranslateTransform3D(_chartBuildOrigin - _currentOriginOffset);
        if (EncVisual.Content is not null)
            EncVisual.Transform = new TranslateTransform3D(_encBuildOrigin - _currentOriginOffset);
        if (SelectionVisual.Content is not null)
            SelectionVisual.Transform = new TranslateTransform3D(_selectionBuildOrigin - _currentOriginOffset);
    }

    internal bool TryProjectGeoToViewportDip(
        double longitudeDegrees,
        double latitudeDegrees,
        double radius,
        double viewportWidth,
        double viewportHeight,
        out Point viewportDip)
    {
        viewportDip = default;
        if (viewportWidth <= 0 || viewportHeight <= 0)
            return false;

        Vector3D camPos = _cameraWorldPosition;
        Vector3D pointVec = SurfaceNormal(longitudeDegrees, latitudeDegrees) * radius;
        Vector3D rel = pointVec - camPos;
        double distToPoint = rel.Length;
        if (distToPoint < 1e-12)
            return false;

        // 단위 구(r=1.0)에 의한 뒷면 차폐 판정
        Vector3D rayDir = rel / distToPoint;
        double b = Vector3D.DotProduct(camPos, rayDir);
        double c = Vector3D.DotProduct(camPos, camPos) - 1.0;
        double disc = b * b - c;
        if (disc > 0)
        {
            double tHit = -b - Math.Sqrt(disc);
            if (tHit > 0 && tHit < distToPoint - 1e-8)
                return false;
        }

        GetCameraBasis(viewportWidth, viewportHeight, out Vector3D forward, out Vector3D right, out Vector3D up, out double tanHalfFovX, out double tanHalfFovY);

        double z = Vector3D.DotProduct(rel, forward);
        if (z <= Camera.NearPlaneDistance)
            return false;

        double x = Vector3D.DotProduct(rel, right);
        double y = Vector3D.DotProduct(rel, up);

        double ndcX = x / (z * tanHalfFovX);
        double ndcY = y / (z * tanHalfFovY);
        if (ndcX < -1.05 || ndcX > 1.05 || ndcY < -1.05 || ndcY > 1.05)
            return false;

        viewportDip = new Point(
            (ndcX + 1.0) * 0.5 * viewportWidth,
            (1.0 - ndcY) * 0.5 * viewportHeight);
        return true;
    }

    internal bool TryPickSurfaceGeo(
        Point viewportDip,
        double viewportWidth,
        double viewportHeight,
        out double longitudeDegrees,
        out double latitudeDegrees)
    {
        longitudeDegrees = 0;
        latitudeDegrees = 0;
        if (viewportWidth <= 0 || viewportHeight <= 0)
            return false;

        GetCameraBasis(viewportWidth, viewportHeight, out Vector3D forward, out Vector3D right, out Vector3D up, out double tanHalfFovX, out double tanHalfFovY);

        double ndcX = (viewportDip.X / viewportWidth) * 2.0 - 1.0;
        double ndcY = 1.0 - (viewportDip.Y / viewportHeight) * 2.0;

        Vector3D rayDir = forward + right * (ndcX * tanHalfFovX) + up * (ndcY * tanHalfFovY);
        rayDir.Normalize();

        Vector3D camPos = _cameraWorldPosition;
        double b = Vector3D.DotProduct(camPos, rayDir);
        double c = Vector3D.DotProduct(camPos, camPos) - 1.0;
        double disc = b * b - c;
        if (disc < 0)
            return false;

        double t = -b - Math.Sqrt(disc);
        if (t <= Camera.NearPlaneDistance)
            return false;

        Vector3D hit = camPos + rayDir * t;
        hit.Normalize();

        latitudeDegrees = Math.Asin(Math.Clamp(hit.Y, -1.0, 1.0)) / ToRadians;
        longitudeDegrees = Math.Atan2(hit.X, hit.Z) / ToRadians;
        return true;
    }

    internal bool TryComputeVisibleBounds(
        double viewportWidth,
        double viewportHeight,
        out VisibleSurfaceBounds bounds)
    {
        bounds = default;
        if (viewportWidth <= 0 || viewportHeight <= 0)
            return false;

        double minDeltaLon = double.PositiveInfinity;
        double maxDeltaLon = double.NegativeInfinity;
        double minLat = double.PositiveInfinity;
        double maxLat = double.NegativeInfinity;
        int hits = 0;

        // 화면 실제 외곽(0.0 ~ 1.0)과 네 모서리까지 포함해 9x9 격자 표본으로 교차 범위를 구한다.
        const int grid = 9;
        for (int iy = 0; iy < grid; iy++)
        {
            double fy = (double)iy / (grid - 1);
            for (int ix = 0; ix < grid; ix++)
            {
                double fx = (double)ix / (grid - 1);
                var pt = new Point(fx * viewportWidth, fy * viewportHeight);
                if (!TryPickSurfaceGeo(pt, viewportWidth, viewportHeight, out double lon, out double lat))
                    continue;

                double delta = Math.IEEERemainder(lon - Longitude, 360.0);
                if (delta < minDeltaLon) minDeltaLon = delta;
                if (delta > maxDeltaLon) maxDeltaLon = delta;
                if (lat < minLat) minLat = lat;
                if (lat > maxLat) maxLat = lat;
                hits++;
            }
        }

        if (hits == 0)
        {
            minDeltaLon = -0.05;
            maxDeltaLon = 0.05;
            minLat = Latitude - 0.05;
            maxLat = Latitude + 0.05;
        }

        double rawWest = Longitude + minDeltaLon;
        double rawEast = Longitude + maxDeltaLon;
        bool crossesAntimeridian = rawWest < -180.0 || rawEast > 180.0;
        double west = Math.Clamp(rawWest, -180.0, 180.0);
        double east = Math.Clamp(rawEast, -180.0, 180.0);
        if (east - west < 1e-5)
        {
            west = Math.Max(-180.0, Longitude - 1e-5);
            east = Math.Min(180.0, Longitude + 1e-5);
        }

        bool nearPole = minLat < -85.0 || maxLat > 85.0;
        double south = Math.Clamp(minLat, -89.9, 89.9);
        double north = Math.Clamp(maxLat, -89.9, 89.9);
        if (north - south < 1e-5)
        {
            south = Math.Max(-89.9, Latitude - 1e-5);
            north = Math.Min(89.9, Latitude + 1e-5);
        }

        var (groundMetersPerPixel, _) = ComputeCenterGroundScale(viewportWidth, viewportHeight);
        int scaleBand = (int)Math.Floor(Math.Log2(Math.Max(1e-7, Distance - 1.0)) * 2.0);
        bool isGlobalOverview = Distance > 2.2 || (east - west) > 35.0 || (north - south) > 25.0;

        bounds = new VisibleSurfaceBounds(
            west, south, east, north,
            crossesAntimeridian, nearPole, isGlobalOverview,
            groundMetersPerPixel, scaleBand);
        return true;
    }

    private void GetCameraBasis(
        double viewportWidth,
        double viewportHeight,
        out Vector3D forward,
        out Vector3D right,
        out Vector3D up,
        out double tanHalfFovX,
        out double tanHalfFovY)
    {
        forward = Camera.LookDirection;
        forward.Normalize();
        right = Vector3D.CrossProduct(forward, Camera.UpDirection);
        right.Normalize();
        up = Vector3D.CrossProduct(right, forward);
        up.Normalize();

        tanHalfFovX = Math.Tan(Camera.FieldOfView * 0.5 * ToRadians);
        tanHalfFovY = tanHalfFovX * (viewportHeight / viewportWidth);
    }

    internal static Vector3D SurfaceNormal(double longitudeDegrees, double latitudeDegrees) =>
        Direction(longitudeDegrees * ToRadians, latitudeDegrees * ToRadians);

    internal static Point3D SurfacePoint(double longitudeDegrees, double latitudeDegrees, double radius = 1.0) =>
        (Point3D)(SurfaceNormal(longitudeDegrees, latitudeDegrees) * radius);

    private static Vector3D Direction(double longitude, double latitude)
    {
        double parallel = Math.Cos(latitude);
        return new Vector3D(parallel * Math.Sin(longitude), Math.Sin(latitude), parallel * Math.Cos(longitude));
    }

    private static MeshGeometry3D CreateSurface()
    {
        const int columns = 144;
        const int rows = 72;
        var mesh = new MeshGeometry3D();
        for (int row = 0; row <= rows; row++)
        {
            double v = (double)row / rows;
            for (int column = 0; column <= columns; column++)
            {
                double u = (double)column / columns;
                Vector3D direction = Direction((u * 2 - 1) * Math.PI, (0.5 - v) * Math.PI);
                mesh.Positions.Add((Point3D)direction);
                mesh.Normals.Add(direction);
                mesh.TextureCoordinates.Add(new Point(u, v));
            }
        }

        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                int top = row * (columns + 1) + column;
                int bottom = top + columns + 1;
                if (row > 0)
                {
                    mesh.TriangleIndices.Add(top);
                    mesh.TriangleIndices.Add(bottom);
                    mesh.TriangleIndices.Add(top + 1);
                }
                if (row < rows - 1)
                {
                    mesh.TriangleIndices.Add(top + 1);
                    mesh.TriangleIndices.Add(bottom);
                    mesh.TriangleIndices.Add(bottom + 1);
                }
            }
        }
        mesh.Freeze();
        return mesh;
    }
}
