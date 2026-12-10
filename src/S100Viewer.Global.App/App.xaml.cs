using System.IO;
using System.Windows;
using S100Viewer.Global.NexoraInterop;

namespace S100Viewer.Global.App;

public partial class App : Application
{
    internal static string BundledNexoraPath { get; } = Path.Combine(
        AppContext.BaseDirectory, "runtime", "nexora", "win-x64", "NEXORA.dll");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0] is "--smoke" or "--smoke-settings")
        {
            RunSmoke(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-s101")
        {
            _ = RunSmokeS101Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage2")
        {
            _ = RunSmokeStage2Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--bench-texture")
        {
            _ = RunBenchTextureAsync(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage3")
        {
            _ = RunSmokeStage3Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage4")
        {
            _ = RunSmokeStage4Async(e.Args);
            return;
        }

        GlobalSettings settings;
        string? settingsError = null;
        try
        {
            settings = GlobalSettings.LoadForStartup(AppContext.BaseDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException
            or ArgumentException or NotSupportedException)
        {
            settings = GlobalSettings.Defaults;
            settingsError = error.Message;
        }

        MainWindow = new MainWindow(settings, settingsError);
        MainWindow.Show();
    }

    private void RunSmoke(string[] args)
    {
        try
        {
            bool checkSettings = args[0] == "--smoke-settings";
            if (args.Length > 2 || (checkSettings && args.Length != 2))
                throw new ArgumentException("--smoke [NEXORA.dll 절대 경로] 또는 --smoke-settings <settings 파일>");

            GlobalSettings settings = checkSettings
                ? GlobalSettings.Read(args[1])
                : GlobalSettings.LoadForStartup(AppContext.BaseDirectory);
            var window = new MainWindow(settings, autoLoadChart: false);
            window.CheckGlobe();
            if (!checkSettings && args.Length == 2)
                _ = NexoraRuntime.Inspect(args[1]);
            else if (File.Exists(BundledNexoraPath))
                _ = NexoraRuntime.Inspect(BundledNexoraPath);

            window.Close();
            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeS101Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-s101 <settings 파일> [캡처 출력 폴더]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var window = new MainWindow(settings, autoLoadChart: false);
            try
            {
                window.CheckGlobe();

                // 1. 실패 및 회복 검증: 잘못된 셀 경로 -> 보호 플래그 -> 정상 셀 열기
                bool invalidPathOk = await window.LoadChartAsync(
                    settings.S101 with { SingleChart = Path.Combine(AppContext.BaseDirectory, "nonexistent_cell.000"), Protected = false },
                    focusAfterLoad: false);
                if (invalidPathOk || window.CurrentScene is not null)
                    throw new InvalidOperationException("잘못된 셀 경로가 성공으로 처리되었습니다.");

                bool protectedOk = await window.LoadChartAsync(
                    settings.S101 with { Protected = true },
                    focusAfterLoad: false);
                if (protectedOk || window.CurrentScene is not null)
                    throw new InvalidOperationException("보호 S-101 플래그가 1단계에서 거절되지 않았습니다.");

                // 2. 정상 비보호 단일 셀 열기
                bool validOk = await window.LoadChartAsync(settings.S101, focusAfterLoad: true);
                if (!validOk || window.CurrentScene is null)
                    throw new InvalidOperationException($"정상 S-101 셀 열기 실패: {window.CurrentSdkStatus}");

                S101ChartScene scene = window.CurrentScene;
                int coastlineCount = scene.Coastlines.Count();
                int buoyCount = scene.Buoys.Count();
                if (coastlineCount == 0 || buoyCount == 0)
                    throw new InvalidOperationException($"해안선({coastlineCount}) 또는 부표({buoyCount})가 비어 있습니다.");

                // 3. 정면(셀 중심) 렌더 및 해안선·부표 픽셀 확인
                if (scene.Bounds is not { } bounds)
                    throw new InvalidOperationException("셀 경계가 계산되지 않았습니다.");

                window.Globe.FocusOn(bounds.CenterLongitudeDegrees, bounds.CenterLatitudeDegrees, 1.18);
                var overviewBitmap = window.RenderViewportBitmap(960, 640);
                var (overviewCoastPx, overviewBuoyPx) = CountEncPixels(overviewBitmap);

                // 부표가 있는 동쪽 해역(Outer Banks / Cape Hatteras) 확대 확인
                var firstBuoy = scene.Buoys.First();
                GeoPoint buoyPt = firstBuoy.Parts[0].Coordinates[0];
                window.Globe.FocusOn(buoyPt.LongitudeDegrees, buoyPt.LatitudeDegrees, 1.07);
                var zoomedBitmap = window.RenderViewportBitmap(960, 640);
                var (zoomCoastPx, zoomBuoyPx) = CountEncPixels(zoomedBitmap);

                // 4. 지구 반대편(뒷면) 회전 시 ENC 객체가 투과되지 않는지 확인
                double oppositeLon = bounds.CenterLongitudeDegrees >= 0
                    ? bounds.CenterLongitudeDegrees - 180.0
                    : bounds.CenterLongitudeDegrees + 180.0;
                window.Globe.FocusOn(oppositeLon, -bounds.CenterLatitudeDegrees, 1.5);
                var backBitmap = window.RenderViewportBitmap(960, 640);
                var (backCoastPx, backBuoyPx) = CountEncPixels(backBitmap);

                if (captureDir is not null)
                {
                    SavePng(overviewBitmap, Path.Combine(captureDir, "s101-overview.png"));
                    SavePng(zoomedBitmap, Path.Combine(captureDir, "s101-buoy-zoom.png"));
                    SavePng(backBitmap, Path.Combine(captureDir, "s101-back-hemisphere.png"));

                    var logLines = new List<string>
                    {
                        $"Status: {window.CurrentSdkStatus}",
                        $"Cells: {string.Join(", ", scene.Cells.Select(c => c.DatasetId))}",
                        $"Objects: total={scene.Objects.Count}, resolved={scene.ResolvedCount}, nonspatial={scene.NonSpatialCount}, unavailable={scene.UnavailableCount}",
                        $"Coastlines: {coastlineCount}, Buoys: {buoyCount}",
                        $"Bounds: W={bounds.WestLongitudeDegrees:F7}, S={bounds.SouthLatitudeDegrees:F7}, E={bounds.EastLongitudeDegrees:F7}, N={bounds.NorthLatitudeDegrees:F7}",
                        $"RenderPixels(overview 1.18R): coastline={overviewCoastPx}, buoy={overviewBuoyPx}",
                        $"RenderPixels(zoom 1.07R @ {buoyPt.LongitudeDegrees:F6},{buoyPt.LatitudeDegrees:F6}): coastline={zoomCoastPx}, buoy={zoomBuoyPx}",
                        $"RenderPixels(back 1.50R @ {oppositeLon:F2},{-bounds.CenterLatitudeDegrees:F2}): coastline={backCoastPx}, buoy={backBuoyPx}",
                    };
                    foreach (S101ChartObject buoy in scene.Buoys)
                    {
                        GeoPoint p = buoy.Parts[0].Coordinates[0];
                        logLines.Add($"Buoy id={buoy.SourceFeatureId} code={buoy.FeatureCode} name={buoy.FeatureName ?? "-"} lon={p.LongitudeDegrees:F7} lat={p.LatitudeDegrees:F7}");
                    }
                    foreach (S101ChartObject coast in scene.Coastlines.Take(5))
                    {
                        GeoPoint p0 = coast.Parts[0].Coordinates[0];
                        logLines.Add($"Coastline(sample) id={coast.SourceFeatureId} sr={coast.Parts[0].SpatialRecordId} pts={coast.Parts[0].Coordinates.Count} start=({p0.LongitudeDegrees:F7},{p0.LatitudeDegrees:F7})");
                    }
                    File.WriteAllLines(Path.Combine(captureDir, "s101-smoke-report.txt"), logLines);
                }

                if (zoomCoastPx == 0 || zoomBuoyPx == 0)
                    throw new InvalidOperationException($"확대 프레임에 해안선({zoomCoastPx}px) 또는 부표({zoomBuoyPx}px) 픽셀이 없습니다.");
                if (backCoastPx > 0 || backBuoyPx > 0)
                    throw new InvalidOperationException($"지구 반대편에서 ENC 픽셀이 비쳐 보입니다 (해안선 {backCoastPx}px, 부표 {backBuoyPx}px).");
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-s101-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private static (int CoastlinePixels, int BuoyPixels) CountEncPixels(System.Windows.Media.Imaging.RenderTargetBitmap bitmap)
    {
        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        int stride = width * 4;
        var pixels = new byte[height * stride];
        bitmap.CopyPixels(pixels, stride, 0);

        int coast = 0;
        int buoy = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte b = pixels[i];
            byte g = pixels[i + 1];
            byte r = pixels[i + 2];
            byte a = pixels[i + 3];
            if (a < 200)
                continue;

            if (r > 220 && g > 180 && b < 60)
                coast++;
            else if (r > 200 && g < 110 && b < 110)
                buoy++;
        }
        return (coast, buoy);
    }

    private static void SavePng(System.Windows.Media.Imaging.BitmapSource bitmap, string path)
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using FileStream fs = File.Create(path);
        encoder.Save(fs);
    }

    private async Task RunSmokeStage2Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage2 <settings 파일> [캡처 출력 폴더]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var watchFirstShow = System.Diagnostics.Stopwatch.StartNew();
            var window = new MainWindow(settings, autoLoadChart: false);
            try
            {
                window.CheckGlobe();
                _ = window.RenderViewportBitmap(960, 640);
                watchFirstShow.Stop();

                long hiresPeakMb = System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
                log.Add($"HiResTexture: {window.Globe.TextureSourceName} {window.Globe.TextureWidth}x{window.Globe.TextureHeight} " +
                        $"decodeMs={window.Globe.TextureDecodeMilliseconds:F1} firstFrameMs={watchFirstShow.Elapsed.TotalMilliseconds:F1} " +
                        $"peakWorkingSetMB={hiresPeakMb} fallback={window.Globe.UsedFallbackTexture}");

                if (!await window.LoadChartAsync(settings.S101, focusAfterLoad: true))
                    throw new InvalidOperationException($"차트 열기 실패: {window.CurrentSdkStatus}");

                const double vw = 960.0;
                const double vh = 640.0;

                // 1. 좌표 왕복 오차 검증 (정면 0도, 기울임 45도, 기울임 60도, 100%/150% DPI)
                double maxDipError = 0;
                foreach (double tilt in new[] { 0.0, 45.0, 60.0 })
                {
                    window.Globe.FocusOn(-75.39, 35.08, 1.09, tilt);
                    foreach (var (lon, lat) in new[] { (-75.3892342, 35.1405103), (-75.3966667, 35.0255556), (-75.7486811, 35.1643361) })
                    {
                        if (!window.Globe.TryProjectGeoToViewportDip(lon, lat, 1.0, vw, vh, out Point dip))
                            throw new InvalidOperationException($"투영 실패: tilt={tilt}, lon={lon}, lat={lat}");
                        if (!window.Globe.TryPickSurfaceGeo(dip, vw, vh, out double rLon, out double rLat))
                            throw new InvalidOperationException($"역투영 실패: tilt={tilt}, dip={dip}");
                        if (!window.Globe.TryProjectGeoToViewportDip(rLon, rLat, 1.0, vw, vh, out Point dip2))
                            throw new InvalidOperationException($"재투영 실패: tilt={tilt}");
                        double dipErr = (dip2 - dip).Length;
                        if (dipErr > maxDipError) maxDipError = dipErr;
                        log.Add($"RoundTrip tilt={tilt:F0} geo=({lon:F6},{lat:F6})->({rLon:F6},{rLat:F6}) dipErr={dipErr:F4}px(96dpi) pxErr150={dipErr * 1.5:F4}px(144dpi)");
                    }
                }
                if (maxDipError * 1.5 >= 1.0)
                    throw new InvalidOperationException($"왕복 오차 초과: {maxDipError * 1.5:F4}px");

                // 2. 정면(0도)에서 id=17 선택 + 측심점 조회
                window.Globe.FocusOn(-75.3892342, 35.1405103, 1.08, 0.0);
                if (!window.Globe.TryProjectGeoToViewportDip(-75.3892342, 35.1405103, EncLayerBuilder.BuoyPickRadius, vw, vh, out Point dip17Front))
                    throw new InvalidOperationException("정면 id=17 투영 실패");
                await window.InspectAtViewportDipAsync(dip17Front, vw, vh);
                if (window.SelectedBuoy?.ChartObject.SourceFeatureId != 17 || window.LastSounding is null)
                    throw new InvalidOperationException($"정면 id=17 선택/측심 실패: {window.CurrentInspectionStatus}");
                log.Add($"FrontPick17: {window.CurrentInspectionStatus}");
                var bmpFront17 = window.RenderViewportBitmap((int)vw, (int)vh);

                // 3. 기울임(45도)에서 id=17 선택
                window.Globe.FocusOn(-75.3892342, 35.1405103, 1.08, 45.0);
                if (!window.Globe.TryProjectGeoToViewportDip(-75.3892342, 35.1405103, EncLayerBuilder.BuoyPickRadius, vw, vh, out Point dip17Tilt))
                    throw new InvalidOperationException("경사 id=17 투영 실패");
                await window.InspectAtViewportDipAsync(dip17Tilt, vw, vh);
                if (window.SelectedBuoy?.ChartObject.SourceFeatureId != 17 || window.LastSounding is null)
                    throw new InvalidOperationException($"경사 id=17 선택/측심 실패: {window.CurrentInspectionStatus}");
                log.Add($"Tilt45Pick17: {window.CurrentInspectionStatus}");
                var bmpTilt17 = window.RenderViewportBitmap((int)vw, (int)vh);

                // 4. 기울임(45도)에서 id=531 선택 (id=17과 뒤바뀌지 않는지 확인)
                window.Globe.FocusOn(-75.3966667, 35.0255556, 1.08, 45.0);
                if (!window.Globe.TryProjectGeoToViewportDip(-75.3966667, 35.0255556, EncLayerBuilder.BuoyPickRadius, vw, vh, out Point dip531Tilt))
                    throw new InvalidOperationException("경사 id=531 투영 실패");
                await window.InspectAtViewportDipAsync(dip531Tilt, vw, vh);
                if (window.SelectedBuoy?.ChartObject.SourceFeatureId != 531 || window.LastSounding is null)
                    throw new InvalidOperationException($"경사 id=531 선택/측심 실패: {window.CurrentInspectionStatus}");
                log.Add($"Tilt45Pick531: {window.CurrentInspectionStatus}");
                var bmpTilt531 = window.RenderViewportBitmap((int)vw, (int)vh);

                // 5. 한도 밖(무자료) 클릭 -> 이전 측심점이 남지 않고 없음 표시
                window.Globe.FocusOn(-79.5, 32.6, 1.15, 0.0);
                await window.InspectAtViewportDipAsync(new Point(vw * 0.5, vh * 0.5), vw, vh);
                if (window.SelectedBuoy is not null || window.LastSounding is not null)
                    throw new InvalidOperationException($"무자료 구역에서 이전 선택/측심이 남았습니다: {window.CurrentInspectionStatus}");
                log.Add($"OutOfRangeSounding: {window.CurrentInspectionStatus}");
                var bmpNotFound = window.RenderViewportBitmap((int)vw, (int)vh);

                // 6. 우주/빈 영역 클릭 -> 지표 교차 없음, 선택 해제
                window.Globe.FocusOn(-75.5, 35.0, 4.5, 0.0);
                await window.InspectAtViewportDipAsync(new Point(12, 12), vw, vh);
                if (window.SelectedBuoy is not null || window.LastSounding is not null)
                    throw new InvalidOperationException($"우주 클릭에서 선택이 해제되지 않았습니다: {window.CurrentInspectionStatus}");
                log.Add($"SpaceClick: {window.CurrentInspectionStatus}");
                var bmpSpace = window.RenderViewportBitmap((int)vw, (int)vh);

                // 7. 지구 반대편에서 부표 투영 불가 확인
                window.Globe.FocusOn(104.6, -35.1, 1.5, 0.0);
                if (window.Globe.TryProjectGeoToViewportDip(-75.3892342, 35.1405103, EncLayerBuilder.BuoyPickRadius, vw, vh, out _))
                    throw new InvalidOperationException("지구 반대편에서 부표가 투영되었습니다.");

                // 8. 동일 카메라·뷰포트에서 고해상도(21600) vs 저해상도(5400) 비교
                window.Globe.FocusOn(-75.8, 35.2, 1.12, 0.0);
                var bmpHiRes = window.RenderViewportBitmap((int)vw, (int)vh);

                var loResWindow = new MainWindow(settings, autoLoadChart: false, texturePackUri: GlobeScene.FallbackTexturePackUri);
                try
                {
                    loResWindow.Globe.FocusOn(-75.8, 35.2, 1.12, 0.0);
                    var bmpLoRes = loResWindow.RenderViewportBitmap((int)vw, (int)vh);
                    log.Add($"LoResTexture: {loResWindow.Globe.TextureSourceName} {loResWindow.Globe.TextureWidth}x{loResWindow.Globe.TextureHeight} " +
                            $"decodeMs={loResWindow.Globe.TextureDecodeMilliseconds:F1}");

                    if (captureDir is not null)
                    {
                        SavePng(bmpFront17, Path.Combine(captureDir, "stage2-front-buoy17.png"));
                        SavePng(bmpTilt17, Path.Combine(captureDir, "stage2-tilt45-buoy17.png"));
                        SavePng(bmpTilt531, Path.Combine(captureDir, "stage2-tilt45-buoy531.png"));
                        SavePng(bmpNotFound, Path.Combine(captureDir, "stage2-sounding-notfound.png"));
                        SavePng(bmpSpace, Path.Combine(captureDir, "stage2-space-click.png"));
                        SavePng(bmpHiRes, Path.Combine(captureDir, "stage2-hires-21600.png"));
                        SavePng(bmpLoRes, Path.Combine(captureDir, "stage2-lores-5400.png"));
                        File.WriteAllLines(Path.Combine(captureDir, "stage2-smoke-report.txt"), log);
                    }
                }
                finally
                {
                    loResWindow.Close();
                }
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage2-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunBenchTextureAsync(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length != 4)
                throw new ArgumentException("--bench-texture <5400|21600> <settings 파일> <출력 파일>");

            string mode = args[1];
            string? uri = mode switch
            {
                "5400" => GlobeScene.FallbackTexturePackUri,
                "21600" => GlobeScene.DefaultTexturePackUri,
                _ => throw new ArgumentException("5400 또는 21600을 지정하세요.")
            };

            GlobalSettings settings = GlobalSettings.Read(args[2]);
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var window = new MainWindow(settings, autoLoadChart: false, texturePackUri: uri);
            try
            {
                _ = window.RenderViewportBitmap(960, 640);
                watch.Stop();
                proc.Refresh();
                double firstFrameMs = watch.Elapsed.TotalMilliseconds;
                double firstWsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                double firstPeakMb = proc.PeakWorkingSet64 / (1024.0 * 1024.0);

                if (!await window.LoadChartAsync(settings.S101, focusAfterLoad: true))
                    throw new InvalidOperationException($"차트 열기 실패: {window.CurrentSdkStatus}");
                _ = window.RenderViewportBitmap(960, 640);
                proc.Refresh();
                double afterLoadWsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                double afterLoadPeakMb = proc.PeakWorkingSet64 / (1024.0 * 1024.0);

                for (int i = 0; i < 20; i++)
                {
                    window.Globe.Orbit(12, (i % 2 == 0) ? 5 : -5);
                    window.Globe.Zoom((i % 2 == 0) ? 120 : -120);
                    _ = window.RenderViewportBitmap(960, 640);
                }
                proc.Refresh();
                double afterPanWsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                double afterPanPeakMb = proc.PeakWorkingSet64 / (1024.0 * 1024.0);
                double rawTexMb = (double)window.Globe.TextureWidth * window.Globe.TextureHeight * 4.0 / (1024.0 * 1024.0);

                string line =
                    $"mode={mode} tex={window.Globe.TextureWidth}x{window.Globe.TextureHeight} rawTexMiB={rawTexMb:F1} " +
                    $"decodeMs={window.Globe.TextureDecodeMilliseconds:F1} firstFrameMs={firstFrameMs:F1} " +
                    $"firstWsMiB={firstWsMb:F1} firstPeakMiB={firstPeakMb:F1} " +
                    $"afterLoadWsMiB={afterLoadWsMb:F1} afterLoadPeakMiB={afterLoadPeakMb:F1} " +
                    $"afterPanZoomWsMiB={afterPanWsMb:F1} afterPanZoomPeakMiB={afterPanPeakMb:F1}";
                File.WriteAllText(args[3], line);
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-bench-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeStage3Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage3 <settings 파일> [캡처 출력 폴더]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var window = new MainWindow(settings, autoLoadChart: false);
            try
            {
                const double vw = 960.0;
                const double vh = 640.0;

                // 1. Area A (Hatteras) 로드
                window.Globe.FocusOn(-75.40, 35.12, 1.06, 0.0);
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true))
                    throw new InvalidOperationException($"Area A 로드 실패: {window.CurrentSdkStatus}");
                watch.Stop();
                proc.Refresh();

                S101ChartScene sceneA = window.CurrentScene ?? throw new InvalidOperationException("Area A scene null");
                string cellsA = string.Join(",", sceneA.Cells.Select(c => c.DatasetId));
                log.Add($"AreaA(Hatteras): firstValidMs={watch.Elapsed.TotalMilliseconds:F1} peakMB={proc.PeakWorkingSet64 / (1024.0 * 1024.0):F1} cells=[{cellsA}] objects={sceneA.Objects.Count} buoys={sceneA.Buoys.Count()}");
                var bmpA = window.RenderViewportBitmap((int)vw, (int)vh);

                // Area A에서 부표 선택 + 측심점 조회 일치 확인
                S101ChartObject? buoyA = sceneA.Buoys.FirstOrDefault();
                if (buoyA is not null)
                {
                    GeoPoint bp = buoyA.Parts[0].Coordinates[0];
                    if (window.Globe.TryProjectGeoToViewportDip(bp.LongitudeDegrees, bp.LatitudeDegrees, EncLayerBuilder.BuoyPickRadius, vw, vh, out Point dipA))
                    {
                        await window.InspectAtViewportDipAsync(dipA, vw, vh);
                        if (window.SelectedBuoy?.ChartObject.DatasetId != buoyA.DatasetId ||
                            window.SelectedBuoy?.ChartObject.SourceFeatureId != buoyA.SourceFeatureId)
                            throw new InvalidOperationException($"Area A 부표 선택 불일치: {window.CurrentInspectionStatus}");
                        log.Add($"AreaABuoyPick: {window.CurrentInspectionStatus}");
                    }
                }

                // 2. Area B (New York, 45도 기울이기) 전환 -> 서로 다른 셀 선택 확인
                window.Globe.FocusOn(-74.02, 40.68, 1.06, 45.0);
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true))
                    throw new InvalidOperationException($"Area B 로드 실패: {window.CurrentSdkStatus}");
                S101ChartScene sceneB = window.CurrentScene ?? throw new InvalidOperationException("Area B scene null");
                string cellsB = string.Join(",", sceneB.Cells.Select(c => c.DatasetId));
                if (cellsA == cellsB)
                    throw new InvalidOperationException($"Area A와 Area B의 셀이 동일합니다: {cellsB}");
                log.Add($"AreaB(NewYork tilt=45): cells=[{cellsB}] objects={sceneB.Objects.Count} buoys={sceneB.Buoys.Count()}");
                var bmpB = window.RenderViewportBitmap((int)vw, (int)vh);

                // 3. 경계 조작: 광역 개요 vs 무자료 해역 구분 + 날짜변경선/극지 범위 안전성
                window.Globe.FocusOn(-75.40, 35.12, 3.6, 0.0);
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh);
                if (window.CurrentScene is not null || !window.CurrentSdkStatus.Contains("광역 개요", StringComparison.Ordinal))
                    throw new InvalidOperationException($"광역 개요 구분 실패: {window.CurrentSdkStatus}");
                log.Add($"GlobalOverview: {window.CurrentSdkStatus}");
                var bmpGlobal = window.RenderViewportBitmap((int)vw, (int)vh);

                window.Globe.FocusOn(-40.0, 25.0, 1.15, 0.0);
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true);
                if (window.CurrentScene is not null || !window.CurrentSdkStatus.Contains("S-101 셀 없음", StringComparison.Ordinal))
                    throw new InvalidOperationException($"무자료 해역 구분 실패: {window.CurrentSdkStatus}");
                log.Add($"OpenOcean: {window.CurrentSdkStatus}");
                var bmpOcean = window.RenderViewportBitmap((int)vw, (int)vh);

                window.Globe.FocusOn(179.9, 52.0, 1.15, 0.0);
                if (!window.Globe.TryComputeVisibleBounds(vw, vh, out VisibleSurfaceBounds antimeridian) ||
                    antimeridian.WestLongitudeDegrees > antimeridian.EastLongitudeDegrees ||
                    antimeridian.EastLongitudeDegrees - antimeridian.WestLongitudeDegrees > 180.0)
                    throw new InvalidOperationException($"날짜변경선 가시 범위 계산 오류: {antimeridian}");
                log.Add($"AntimeridianBounds: W={antimeridian.WestLongitudeDegrees:F2} E={antimeridian.EastLongitudeDegrees:F2} crosses={antimeridian.CrossesAntimeridian}");

                window.Globe.FocusOn(0.0, 89.0, 1.15, 0.0);
                if (!window.Globe.TryComputeVisibleBounds(vw, vh, out VisibleSurfaceBounds pole) ||
                    pole.SouthLatitudeDegrees < -89.9 || pole.NorthLatitudeDegrees > 89.9)
                    throw new InvalidOperationException($"극지 가시 범위 계산 오류: {pole}");
                log.Add($"PoleBounds: S={pole.SouthLatitudeDegrees:F2} N={pole.NorthLatitudeDegrees:F2} nearPole={pole.NearPole}");

                // 4. 빠른 A -> B -> A 이동(경합/취소) -> 최종 Area A 일치 확인
                window.Globe.FocusOn(-74.02, 40.68, 1.06, 0.0);
                Task<bool> reqB = window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true);
                window.Globe.FocusOn(-75.40, 35.12, 1.06, 0.0);
                Task<bool> reqA = window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true);
                await Task.WhenAll(reqB, reqA);
                // pending reload가 예약되었을 수 있으므로 잠시 후 최종 상태 확인
                await Task.Delay(500);
                if (window.CurrentScene is null)
                    await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true);
                string finalCells = string.Join(",", window.CurrentScene!.Cells.Select(c => c.DatasetId));
                if (finalCells != cellsA)
                    throw new InvalidOperationException($"빠른 A->B->A 이동 후 최종 셀 불일치: expected=[{cellsA}], got=[{finalCells}]");
                log.Add($"RapidABATransition: finalCells=[{finalCells}]");

                // 5. 오류와 회복: 잘못된 카탈로그 -> 이전 유효 장면 유지 확인 -> 정상 카탈로그 재시도
                bool badOk = await window.RefreshExchangeSceneForCurrentViewAsync(
                    vw, vh, forceReload: true,
                    overrideSettings: settings.S101 with { BaseSource = Path.Combine(AppContext.BaseDirectory, "missing_catalog.xml") });
                if (badOk || window.CurrentScene is null || !window.CurrentSdkStatus.Contains("이전 유효 장면 유지", StringComparison.Ordinal))
                    throw new InvalidOperationException($"오류 시 이전 장면 유지 실패: {window.CurrentSdkStatus}");
                log.Add($"ErrorPreservedScene: {window.CurrentSdkStatus}");

                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101))
                    throw new InvalidOperationException($"정상 카탈로그 복구 실패: {window.CurrentSdkStatus}");
                log.Add($"RecoveredScene: {window.CurrentSdkStatus}");

                if (captureDir is not null)
                {
                    SavePng(bmpA, Path.Combine(captureDir, "stage3-area-a-hatteras.png"));
                    SavePng(bmpB, Path.Combine(captureDir, "stage3-area-b-charleston-tilt45.png"));
                    SavePng(bmpGlobal, Path.Combine(captureDir, "stage3-global-overview.png"));
                    SavePng(bmpOcean, Path.Combine(captureDir, "stage3-open-ocean.png"));
                    File.WriteAllLines(Path.Combine(captureDir, "stage3-smoke-report.txt"), log);
                }
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage3-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeStage4Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage4 <korea settings 파일> [캡처 출력 폴더]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var window = new MainWindow(settings, autoLoadChart: false);
            try
            {
                const double vw = 960.0;
                const double vh = 640.0;

                // 1. 보호 오류·재시도 시험 (Permit 누락 / 서명 누락 / 신뢰 루트 오류 / OEM 누락 -> 무자료로 표시하지 않음)
                window.Globe.FocusOn(settings.Viewer.Longitude, settings.Viewer.Latitude, settings.Viewer.Distance, 0.0);

                var badCases = new (string Label, S101Settings Bad)[]
                {
                    ("MissingPermit", settings.S101 with { Permit = Path.Combine(AppContext.BaseDirectory, "missing_permit.xml") }),
                    ("MissingSig", settings.S101 with { PermitSignature = Path.Combine(AppContext.BaseDirectory, "missing_permit.sign") }),
                    ("MissingTrust", settings.S101 with { TrustRoot = Path.Combine(AppContext.BaseDirectory, "missing_trust.crt") }),
                    ("MissingOem", settings.S101 with { OemModule = Path.Combine(AppContext.BaseDirectory, "missing_oem.dll") }),
                };

                foreach (var (label, badS101) in badCases)
                {
                    bool ok = await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: badS101);
                    if (ok || window.CurrentScene is not null || window.CurrentSdkStatus.Contains("S-101 셀 없음", StringComparison.Ordinal))
                        throw new InvalidOperationException($"{label} 오류가 무자료 또는 성공으로 처리됨: {window.CurrentSdkStatus}");
                    log.Add($"AuthError({label}): {window.CurrentSdkStatus}");
                }

                // 2. 정상 한국 보호 Exchange Set 로드 — 부산항 (129.08E, 35.05N)
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101))
                    throw new InvalidOperationException($"부산항 보호 로드 실패: {window.CurrentSdkStatus}");
                watch.Stop();
                proc.Refresh();

                S101ChartScene busanScene = window.CurrentScene ?? throw new InvalidOperationException("부산 scene null");
                string busanCells = string.Join(",", busanScene.Cells.Select(c => c.DatasetId));
                int busanCoast = busanScene.Coastlines.Count();
                int busanBuoys = busanScene.Buoys.Count();
                if (busanCoast == 0 || busanBuoys == 0)
                    throw new InvalidOperationException($"부산 해안선({busanCoast}) 또는 부표({busanBuoys})가 비어 있습니다.");

                var bmpBusanFront = window.RenderViewportBitmap((int)vw, (int)vh);
                var (busanCoastPx, busanBuoyPx) = CountEncPixels(bmpBusanFront);
                if (busanCoastPx == 0 || busanBuoyPx == 0)
                    throw new InvalidOperationException($"부산 첫 화면에 해안선({busanCoastPx}px) 또는 부표({busanBuoyPx}px) 픽셀이 없습니다.");

                log.Add($"BusanFront: firstValidMs={watch.Elapsed.TotalMilliseconds:F1} peakMB={proc.PeakWorkingSet64 / (1024.0 * 1024.0):F1} " +
                        $"status=[{window.CurrentSdkStatus}] pixels(coast={busanCoastPx},buoy={busanBuoyPx})");

                // 부산 45도 기울이기 + 부표 선택 + 측심점 조회
                S101ChartObject busanBuoy = busanScene.Buoys.First();
                GeoPoint busanBuoyPt = busanBuoy.Parts[0].Coordinates[0];
                window.Globe.FocusOn(busanBuoyPt.LongitudeDegrees, busanBuoyPt.LatitudeDegrees, 1.045, 45.0);
                if (!window.Globe.TryProjectGeoToViewportDip(busanBuoyPt.LongitudeDegrees, busanBuoyPt.LatitudeDegrees, EncLayerBuilder.BuoyPickRadius, vw, vh, out Point busanDip))
                    throw new InvalidOperationException("부산 부표 투영 실패");
                await window.InspectAtViewportDipAsync(busanDip, vw, vh);
                if (window.SelectedBuoy?.ChartObject.DatasetId != busanBuoy.DatasetId ||
                    window.SelectedBuoy?.ChartObject.SourceFeatureId != busanBuoy.SourceFeatureId)
                    throw new InvalidOperationException($"부산 부표 선택 불일치: {window.CurrentInspectionStatus}");
                log.Add($"BusanTilt45Inspect: {window.CurrentInspectionStatus}");
                var bmpBusanTilt = window.RenderViewportBitmap((int)vw, (int)vh);

                // 3. 인천항 (126.60E, 37.45N, 45도) 전환 -> 셀 교체 및 이전 부표/측심 초기화 확인
                window.Globe.FocusOn(126.60, 37.45, 1.05, 45.0);
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101))
                    throw new InvalidOperationException($"인천항 보호 로드 실패: {window.CurrentSdkStatus}");
                if (window.SelectedBuoy is not null || window.LastSounding is not null)
                    throw new InvalidOperationException("인천 전환 후 이전 부산 부표/측심 선택이 남아 있습니다.");

                S101ChartScene incheonScene = window.CurrentScene ?? throw new InvalidOperationException("인천 scene null");
                string incheonCells = string.Join(",", incheonScene.Cells.Select(c => c.DatasetId));
                if (incheonCells == busanCells)
                    throw new InvalidOperationException($"부산과 인천 셀이 동일합니다: {incheonCells}");
                log.Add($"IncheonTilt45: status=[{window.CurrentSdkStatus}]");

                S101ChartObject? incheonBuoy = incheonScene.Buoys.FirstOrDefault();
                if (incheonBuoy is not null)
                {
                    GeoPoint ibp = incheonBuoy.Parts[0].Coordinates[0];
                    window.Globe.FocusOn(ibp.LongitudeDegrees, ibp.LatitudeDegrees, 1.045, 45.0);
                    if (window.Globe.TryProjectGeoToViewportDip(ibp.LongitudeDegrees, ibp.LatitudeDegrees, EncLayerBuilder.BuoyPickRadius, vw, vh, out Point incheonDip))
                    {
                        await window.InspectAtViewportDipAsync(incheonDip, vw, vh);
                        if (window.SelectedBuoy?.ChartObject.DatasetId != incheonBuoy.DatasetId ||
                            window.SelectedBuoy?.ChartObject.SourceFeatureId != incheonBuoy.SourceFeatureId)
                            throw new InvalidOperationException($"인천 부표 선택 불일치: {window.CurrentInspectionStatus}");
                        log.Add($"IncheonTilt45Inspect: {window.CurrentInspectionStatus}");
                    }
                }
                var bmpIncheonTilt = window.RenderViewportBitmap((int)vw, (int)vh);

                // 4. 부산 복귀 및 빠른 A->B->A 전환 확인
                window.Globe.FocusOn(settings.Viewer.Longitude, settings.Viewer.Latitude, settings.Viewer.Distance, 0.0);
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101))
                    throw new InvalidOperationException($"부산 복귀 실패: {window.CurrentSdkStatus}");
                string returnedCells = string.Join(",", window.CurrentScene!.Cells.Select(c => c.DatasetId));
                if (returnedCells != busanCells)
                    throw new InvalidOperationException($"부산 복귀 셀 불일치: expected=[{busanCells}], got=[{returnedCells}]");
                log.Add($"ReturnedToBusan: cells=[{returnedCells}]");

                // 5. 무자료 해역 구분 확인
                window.Globe.FocusOn(-40.0, 25.0, 1.12, 0.0);
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101);
                if (window.CurrentScene is not null || !window.CurrentSdkStatus.Contains("S-101 셀 없음", StringComparison.Ordinal))
                    throw new InvalidOperationException($"무자료 해역 구분 실패: {window.CurrentSdkStatus}");
                log.Add($"EmptySea: {window.CurrentSdkStatus}");

                if (captureDir is not null)
                {
                    SavePng(bmpBusanFront, Path.Combine(captureDir, "stage4-busan-front.png"));
                    SavePng(bmpBusanTilt, Path.Combine(captureDir, "stage4-busan-tilt45-buoy.png"));
                    SavePng(bmpIncheonTilt, Path.Combine(captureDir, "stage4-incheon-tilt45-buoy.png"));
                    File.WriteAllLines(Path.Combine(captureDir, "stage4-smoke-report.txt"), log);
                }
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage4-error.txt"), error.ToString());
            Shutdown(1);
        }
    }
}
