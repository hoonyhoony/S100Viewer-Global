using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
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
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage5")
        {
            _ = RunSmokeStage5Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage51")
        {
            _ = RunSmokeStage51Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage52")
        {
            _ = RunSmokeStage52Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage53")
        {
            _ = RunSmokeStage53Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage54")
        {
            _ = RunSmokeStage54Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-stage55")
        {
            _ = RunSmokeStage55Async(e.Args);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--bench-stage52-first")
        {
            _ = RunBenchStage52FirstAsync(e.Args);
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
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101, renderPortrayalPatch: false))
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
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101, renderPortrayalPatch: false))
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
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, overrideSettings: settings.S101, renderPortrayalPatch: false))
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

    private async Task RunSmokeStage5Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage5 <korea settings 파일> [캡처 출력 폴더]");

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
                const double vw = 1200.0;
                const double vh = 760.0;

                // 1. 부산항 곡면 PC/Lua 해도 첫 화면 로드
                window.Globe.FocusOn(settings.Viewer.Longitude, settings.Viewer.Latitude, settings.Viewer.Distance, 0.0);
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"부산 곡면 해도 로드 실패: {window.CurrentSdkStatus}");
                watch.Stop();
                proc.Refresh();

                RenderPatchData patch = window.LastRenderPatch ?? throw new InvalidOperationException("RenderPatchData null");
                BitmapSource planarBmp = window.LastPlanarBitmap ?? throw new InvalidOperationException("LastPlanarBitmap null");
                S101ChartScene busanScene = window.CurrentScene ?? throw new InvalidOperationException("부산 scene null");
                if (window.Globe.ChartVisual.Content is null || window.Globe.EncVisual.Content is not null)
                    throw new InvalidOperationException("곡면 해도 레이어 활성 또는 기존 노란선/빨간점 비표시 조건 불일치");

                var bmpFullFront = window.RenderFullWindowBitmap((int)vw, (int)vh);
                var bmpGlobeFront = window.RenderViewportBitmap((int)vw, (int)vh);

                log.Add($"BusanCurvedFront: firstValidMs={watch.Elapsed.TotalMilliseconds:F1} peakMB={proc.PeakWorkingSet64 / (1024.0 * 1024.0):F1} " +
                        $"patch={patch.Width}x{patch.Height} proj={patch.ProjectionType} m/px={patch.GroundMetersPerPixel:F2} " +
                        $"renderMs={patch.RenderMilliseconds:F1} fallbacks={patch.PortrayalFallbacks} status=[{window.CurrentSdkStatus}]");

                // 2. 부산 45도 기울임 + 부표 클릭 -> 객체·측심 정보 카드 표시
                S101ChartObject busanBuoy = busanScene.Buoys.First();
                GeoPoint bp = busanBuoy.Parts[0].Coordinates[0];
                window.Globe.FocusOn(bp.LongitudeDegrees, bp.LatitudeDegrees, 1.032, 45.0);
                window.UpdateCameraStatus();
                if (!window.Globe.TryProjectGeoToViewportDip(bp.LongitudeDegrees, bp.LatitudeDegrees, EncLayerBuilder.BuoyPickRadius, vw, vh - 80, out Point buoyDip))
                    throw new InvalidOperationException("부산 부표 투영 실패");
                await window.InspectAtViewportDipAsync(buoyDip, vw, vh - 80);
                if (window.SelectedBuoy is null || window.LastSounding is null)
                    throw new InvalidOperationException($"부표/측심 조회 실패: {window.CurrentInspectionStatus}");
                log.Add($"BusanTilt45Card: {window.CurrentInspectionStatus}");
                var bmpFullTiltCard = window.RenderFullWindowBitmap((int)vw, (int)vh);

                // 3. 인천항 전환 후 부산 복귀
                window.Globe.FocusOn(126.60, 37.45, 1.045, 45.0);
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"인천 곡면 해도 로드 실패: {window.CurrentSdkStatus}");
                var bmpIncheon = window.RenderViewportBitmap((int)vw, (int)vh);
                log.Add($"IncheonCurved: {window.CurrentSdkStatus}");

                if (captureDir is not null)
                {
                    SavePng(planarBmp, Path.Combine(captureDir, "stage5-busan-planar.png"));
                    SavePng(bmpGlobeFront, Path.Combine(captureDir, "stage5-busan-curved-front.png"));
                    SavePng(bmpFullFront, Path.Combine(captureDir, "stage5-ui-front.png"));
                    SavePng(bmpFullTiltCard, Path.Combine(captureDir, "stage5-ui-tilt45-card.png"));
                    SavePng(bmpIncheon, Path.Combine(captureDir, "stage5-incheon-curved-tilt45.png"));
                    File.WriteAllLines(Path.Combine(captureDir, "stage5-smoke-report.txt"), log);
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
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage5-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeStage51Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage51 <korea settings 파일> [캡처 출력 폴더]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            const double vw = 1200.0;
            const double vh = 760.0;

            var swFirst = System.Diagnostics.Stopwatch.StartNew();
            var window = new MainWindow(settings, autoLoadChart: false);
            try
            {
                // 1. 부산 첫 유효 화면 계측 (Stage 5와 동일 기준: RefreshExchangeSceneForCurrentViewAsync 완료 시점)
                window.Globe.FocusOn(129.08, 35.05, 1.038, 0.0);
                window.UpdateCameraStatus();
                var swValid = System.Diagnostics.Stopwatch.StartNew();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"부산 초기 로드 실패: {window.CurrentSdkStatus}");
                swValid.Stop();
                var bmpBusanFront = window.RenderFullWindowBitmap((int)vw, (int)vh);
                swFirst.Stop();
                proc.Refresh();

                RenderPatchData busanPatch = window.LastRenderPatch ?? throw new InvalidOperationException("Busan patch null");
                log.Add($"BusanFirstDisplay: firstValidMs={swValid.Elapsed.TotalMilliseconds:F1} totalWithCaptureMs={swFirst.Elapsed.TotalMilliseconds:F1} renderMs={busanPatch.RenderMilliseconds:F1} " +
                        $"scale=1:{busanPatch.EffectiveDisplayScale:F0} m/px={busanPatch.GroundMetersPerPixel:F2} peakMB={proc.PeakWorkingSet64 / (1024.0 * 1024.0):F1}");
                log.Add($"BusanTelemetry: {window.LastLoadTelemetrySummary}");

                // 2. 같은 해역 내 팬(비트맵 캡처 제외한 실제 화면 반응 시간 + 선명한 해도 완성 시간)
                var inputTimes = new List<double>();
                for (int i = 0; i < 30; i++)
                {
                    var swIn = System.Diagnostics.Stopwatch.StartNew();
                    window.Globe.Orbit((i % 2 == 0) ? 4 : -4, 0);
                    window.UpdateCameraStatus();
                    swIn.Stop();
                    inputTimes.Add(swIn.Elapsed.TotalMilliseconds);
                }
                inputTimes.Sort();
                double avgPanInputMs = inputTimes.Average();
                double p95PanInputMs = inputTimes[(int)(inputTimes.Count * 0.95) - 1];
                var swPanHit = System.Diagnostics.Stopwatch.StartNew();
                bool hitOk = await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh);
                swPanHit.Stop();
                log.Add($"PanTiming(noBitmapCapture): inputAvgMs={avgPanInputMs:F3} inputP95Ms={p95PanInputMs:F3} sharpChartOk={hitOk} sharpCompleteMs={swPanHit.Elapsed.TotalMilliseconds:F2}");

                // 3. 같은 셀 내 줌인 (실제 줌 입력 반응 시간 + 선명한 해도 재렌더 시간) & 커서 앵커 정밀도 (0도, 45도)
                foreach (double tilt in new[] { 0.0, 45.0 })
                {
                    window.Globe.FocusOn(129.08, 35.05, 1.038, tilt);
                    var cursor = new Point(420, 310);
                    if (!window.Globe.TryPickSurfaceGeo(cursor, vw, vh, out double lon0, out double lat0))
                        throw new InvalidOperationException($"커서 지리점 획득 실패 tilt={tilt}");
                    var swZoomIn = System.Diagnostics.Stopwatch.StartNew();
                    window.Globe.ZoomAt(120, cursor, vw, vh);
                    window.UpdateCameraStatus();
                    swZoomIn.Stop();
                    if (!window.Globe.TryProjectGeoToViewportDip(lon0, lat0, 1.0, vw, vh, out Point afterDip))
                        throw new InvalidOperationException($"커서 재투영 실패 tilt={tilt}");
                    double driftPx = (afterDip - cursor).Length;
                    if (driftPx > 2.0)
                        throw new InvalidOperationException($"커서 앵커 줌 오차 초과 tilt={tilt}: {driftPx:F2}px");
                    log.Add($"CursorAnchorZoom(tilt={tilt:F0}): inputMs={swZoomIn.Elapsed.TotalMilliseconds:F3} driftPx={driftPx:F4}");
                }

                // 4. 부산 실제 부표 위치에서 근접(1.000060R, tilt=45) 및 최대 확대(1.000006R) 비교
                S101ChartScene busanScene = window.CurrentScene ?? throw new InvalidOperationException("Busan scene null");
                S101ChartObject busanBuoy = busanScene.Buoys
                    .OrderBy(b =>
                    {
                        GeoPoint p = b.Parts[0].Coordinates[0];
                        return Math.Abs(p.LongitudeDegrees - 129.08) + Math.Abs(p.LatitudeDegrees - 35.05);
                    })
                    .First();
                GeoPoint buoyPt = busanBuoy.Parts[0].Coordinates[0];

                window.Globe.FocusOn(129.08, 35.05, 1.00006, 45.0);
                window.UpdateCameraStatus();
                var swZoomSharp = System.Diagnostics.Stopwatch.StartNew();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"부산 근접 확대 실패: {window.CurrentSdkStatus} | {window.LastLoadTelemetrySummary}");
                swZoomSharp.Stop();
                RenderPatchData closePatch = window.LastRenderPatch!;
                var (closeScreenMpp, closeScreenScale) = window.Globe.ComputeCenterGroundScale(vw, vh);
                log.Add($"BusanCloseZoom: dist={window.Globe.Distance:F6}R sharpCompleteMs={swZoomSharp.Elapsed.TotalMilliseconds:F1} " +
                        $"screenScale=1:{closeScreenScale:F1} screenMpp={closeScreenMpp:F4} sdkScale=1:{closePatch.EffectiveDisplayScale:F1} sdkMpp={closePatch.GroundMetersPerPixel:F4}");
                var bmpBusanClose = window.RenderFullWindowBitmap((int)vw, (int)vh);

                // 실제 부표 위치 최대 확대 (1.000006R)
                window.Globe.FocusOn(buoyPt.LongitudeDegrees, buoyPt.LatitudeDegrees, 1.000006, 0.0);
                window.UpdateCameraStatus();
                var swBuoyMax = System.Diagnostics.Stopwatch.StartNew();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"부산 부표 최대 확대 실패 ({buoyPt.LongitudeDegrees:F5},{buoyPt.LatitudeDegrees:F5}): {window.CurrentSdkStatus}");
                swBuoyMax.Stop();
                RenderPatchData buoyMaxPatch = window.LastRenderPatch!;
                var (buoyScreenMpp, buoyScreenScale) = window.Globe.ComputeCenterGroundScale(vw, vh);
                log.Add($"BusanBuoyMaxZoom: id={busanBuoy.DatasetId}#{busanBuoy.SourceFeatureId} lon={buoyPt.LongitudeDegrees:F5} lat={buoyPt.LatitudeDegrees:F5} " +
                        $"dist={window.Globe.Distance:F6}R sharpCompleteMs={swBuoyMax.Elapsed.TotalMilliseconds:F1} " +
                        $"screenScale=1:{buoyScreenScale:F1} screenMpp={buoyScreenMpp:F4} sdkScale=1:{buoyMaxPatch.EffectiveDisplayScale:F1} sdkMpp={buoyMaxPatch.GroundMetersPerPixel:F4}");
                var bmpBuoyMax = window.RenderFullWindowBitmap((int)vw, (int)vh);

                // 5. 서해안 (125.872E, 35.303N, 1.025R) 가장자리 충전 및 1:100 최대 확대
                window.Globe.FocusOn(125.872, 35.303, 1.025, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"서해안 1.025R 로드 실패: {window.CurrentSdkStatus}");
                RenderPatchData wcPatch = window.LastRenderPatch!;
                if (!window.Globe.TryComputeVisibleBounds(vw, vh, out VisibleSurfaceBounds wcVis))
                    throw new InvalidOperationException("서해안 가시 범위 계산 실패");
                bool coversW = wcPatch.EffectiveBounds.WestLongitudeDegrees <= wcVis.WestLongitudeDegrees + 1e-4;
                bool coversE = wcPatch.EffectiveBounds.EastLongitudeDegrees >= wcVis.EastLongitudeDegrees - 1e-4;
                bool coversS = wcPatch.EffectiveBounds.SouthLatitudeDegrees <= wcVis.SouthLatitudeDegrees + 1e-4;
                bool coversN = wcPatch.EffectiveBounds.NorthLatitudeDegrees >= wcVis.NorthLatitudeDegrees - 1e-4;
                log.Add($"WestCoast1025: vis=({wcVis.WestLongitudeDegrees:F4},{wcVis.SouthLatitudeDegrees:F4},{wcVis.EastLongitudeDegrees:F4},{wcVis.NorthLatitudeDegrees:F4}) " +
                        $"eff=({wcPatch.EffectiveBounds.WestLongitudeDegrees:F4},{wcPatch.EffectiveBounds.SouthLatitudeDegrees:F4},{wcPatch.EffectiveBounds.EastLongitudeDegrees:F4},{wcPatch.EffectiveBounds.NorthLatitudeDegrees:F4}) " +
                        $"coversEdges=({coversW},{coversS},{coversE},{coversN})");
                var bmpWc1025 = window.RenderFullWindowBitmap((int)vw, (int)vh);

                // 서해안 1:100 최대 확대 (Distance = 1.000006R)
                window.Globe.FocusOn(125.872, 35.303, 1.000006, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"서해안 1:100 확대 실패: {window.CurrentSdkStatus}");
                RenderPatchData wcMaxPatch = window.LastRenderPatch!;
                log.Add($"WestCoastMaxZoom: dist={window.Globe.Distance:F6}R scale=1:{wcMaxPatch.EffectiveDisplayScale:F1} m/px={wcMaxPatch.GroundMetersPerPixel:F4}");
                var bmpWcMax = window.RenderFullWindowBitmap((int)vw, (int)vh);

                // 6. 부산 -> 인천 -> 부산 재방문 속도 측정
                var swIncheon = System.Diagnostics.Stopwatch.StartNew();
                window.Globe.FocusOn(126.60, 37.45, 1.045, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"인천 전환 실패: {window.CurrentSdkStatus}");
                swIncheon.Stop();

                var swReturn = System.Diagnostics.Stopwatch.StartNew();
                window.Globe.FocusOn(129.08, 35.05, 1.038, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"부산 복귀 실패: {window.CurrentSdkStatus}");
                swReturn.Stop();
                log.Add($"BusanToIncheonMs={swIncheon.Elapsed.TotalMilliseconds:F1} IncheonToBusanMs={swReturn.Elapsed.TotalMilliseconds:F1}");

                if (captureDir is not null)
                {
                    SavePng(bmpBusanFront, Path.Combine(captureDir, "after-busan-front.png"));
                    SavePng(bmpBusanClose, Path.Combine(captureDir, "after-busan-tilt45-close.png"));
                    SavePng(bmpBuoyMax, Path.Combine(captureDir, "after-busan-buoy-maxzoom.png"));
                    SavePng(bmpWc1025, Path.Combine(captureDir, "after-westcoast-1025.png"));
                    SavePng(bmpWcMax, Path.Combine(captureDir, "after-westcoast-maxzoom100.png"));
                    File.WriteAllLines(Path.Combine(captureDir, "stage51-smoke-report.txt"), log);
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
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage51-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private static Task WaitNextRenderedFrameAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            System.Windows.Media.CompositionTarget.Rendering -= handler;
            tcs.TrySetResult();
        };
        System.Windows.Media.CompositionTarget.Rendering += handler;
        return tcs.Task;
    }

    private async Task RunBenchStage52FirstAsync(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--bench-stage52-first <settings> [out.txt]");

            var swProc = System.Diagnostics.Stopwatch.StartNew();
            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? outFile = args.Length == 3 ? args[2] : null;
            var log = new List<string>();
            var proc = System.Diagnostics.Process.GetCurrentProcess();

            var window = new MainWindow(settings, autoLoadChart: false)
            {
                Width = 1200,
                Height = 760,
                Left = 40,
                Top = 40,
                WindowStartupLocation = WindowStartupLocation.Manual
            };

            try
            {
                window.Show();
                await WaitNextRenderedFrameAsync();
                double firstGlobeMs = swProc.Elapsed.TotalMilliseconds;

                double vw = window.GlobeSurface.ActualWidth > 1 ? window.GlobeSurface.ActualWidth : 1200.0;
                double vh = window.GlobeSurface.ActualHeight > 1 ? window.GlobeSurface.ActualHeight : 760.0;
                if (settings.Viewer.InitialDisplayScale is { } initScale)
                    window.Globe.FocusOnScale(settings.Viewer.Longitude, settings.Viewer.Latitude, initScale, vw, vh, 0.0);
                else
                    window.Globe.FocusOn(settings.Viewer.Longitude, settings.Viewer.Latitude, settings.Viewer.Distance, 0.0);
                window.UpdateCameraStatus();

                var swLoad = System.Diagnostics.Stopwatch.StartNew();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"부산 로드 실패: {window.CurrentSdkStatus}");
                await WaitNextRenderedFrameAsync();
                swLoad.Stop();
                double firstChartTotalMs = swProc.Elapsed.TotalMilliseconds;
                proc.Refresh();

                RenderPatchData patch = window.LastRenderPatch ?? throw new InvalidOperationException("patch null");
                var (mppX, scaleX, mppY, scaleY) = window.Globe.ComputeCenterHorizontalAndVerticalScale(vw, vh);
                log.Add($"FirstFrame: globeMs={firstGlobeMs:F1} loadToFrameMs={swLoad.Elapsed.TotalMilliseconds:F1} procToChartMs={firstChartTotalMs:F1} " +
                        $"tex={window.Globe.TextureWidth}x{window.Globe.TextureHeight} peakMB={proc.PeakWorkingSet64 / (1024.0 * 1024.0):F1}");
                log.Add($"Scale: vw={vw:F0}x{vh:F0} screenX=1:{scaleX:F0}({mppX:F2}m/DIP) screenY=1:{scaleY:F0}({mppY:F2}m/DIP) " +
                        $"sdk=1:{patch.EffectiveDisplayScale:F0}({patch.GroundMetersPerPixel:F2}m/texel) req=1:{patch.RequestedDisplayScale:F0} mode={patch.DisplayMode}");
                log.Add($"Telemetry: {window.LastLoadTelemetrySummary}");
                if (window.LastSceneDiagnostics?.CellTimings is { Count: > 0 } timings)
                {
                    string cells = string.Join("; ", timings.Select(t =>
                        $"{t.DatasetId.Split(':').Last()}[m={t.ModelSource},c={t.CompiledSource},hit={t.PreparedCacheHit},lua={t.LuaMs:F0}ms,unp={(t.ModelUnprotectUs + t.CompiledUnprotectUs) / 1000.0:F1}ms]"));
                    log.Add($"CellTimings: {cells}");
                }

                // In-process Busan -> Incheon -> Busan revisit
                var swInch = System.Diagnostics.Stopwatch.StartNew();
                window.Globe.FocusOnScale(126.60, 37.45, 175000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"인천 전환 실패: {window.CurrentSdkStatus}");
                await WaitNextRenderedFrameAsync();
                swInch.Stop();

                var swRet = System.Diagnostics.Stopwatch.StartNew();
                if (settings.Viewer.InitialDisplayScale is { } s2)
                    window.Globe.FocusOnScale(settings.Viewer.Longitude, settings.Viewer.Latitude, s2, vw, vh, 0.0);
                else
                    window.Globe.FocusOn(settings.Viewer.Longitude, settings.Viewer.Latitude, settings.Viewer.Distance, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"부산 복귀 실패: {window.CurrentSdkStatus}");
                await WaitNextRenderedFrameAsync();
                swRet.Stop();
                log.Add($"Revisit: busanToIncheonMs={swInch.Elapsed.TotalMilliseconds:F1} incheonToBusanMs={swRet.Elapsed.TotalMilliseconds:F1} returnTelemetry=[{window.LastLoadTelemetrySummary}]");

                if (outFile is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
                    File.WriteAllLines(outFile, log);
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
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-bench-stage52-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeStage52Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage52 <settings> [captureDir]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            var window = new MainWindow(settings, autoLoadChart: false)
            {
                Width = 1200,
                Height = 760,
                Left = 40,
                Top = 40,
                WindowStartupLocation = WindowStartupLocation.Manual
            };

            try
            {
                window.Show();
                await WaitNextRenderedFrameAsync();
                double vw = window.GlobeSurface.ActualWidth > 1 ? window.GlobeSurface.ActualWidth : 1200.0;
                double vh = window.GlobeSurface.ActualHeight > 1 ? window.GlobeSurface.ActualHeight : 760.0;

                // 1. Scale parity table at DisplayMode=0 (matching S100Viewer default) across Busan, West Coast, Busan Buoy
                await window.SetDisplayModeAsync(0);
                var scaleTargets = new (string Name, double Lon, double Lat, double[] Scales)[]
                {
                    ("busan", 129.08, 35.05, new[] { 500000.0, 175000.0, 50000.0, 10000.0, 2500.0, 100.0 }),
                    ("westcoast", 125.872, 35.303, new[] { 500000.0, 175000.0, 50000.0, 10000.0, 2500.0, 100.0 }),
                    ("busan_buoy", 128.90000, 34.76667, new[] { 50000.0, 10000.0, 2500.0, 500.0, 100.0 }),
                };

                foreach (var (name, lon, lat, scales) in scaleTargets)
                {
                    bool firstAtLoc = true;
                    foreach (double sc in scales)
                    {
                        window.Globe.FocusOnScale(lon, lat, sc, vw, vh, 0.0);
                        window.UpdateCameraStatus();
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: firstAtLoc, renderPortrayalPatch: true))
                            throw new InvalidOperationException($"{name} 1:{sc} 로드 실패: {window.CurrentSdkStatus}");
                        await WaitNextRenderedFrameAsync();
                        sw.Stop();
                        firstAtLoc = false;

                        RenderPatchData p = window.LastRenderPatch!;
                        var (mppX, sx, mppY, sy) = window.Globe.ComputeCenterHorizontalAndVerticalScale(vw, vh);
                        window.Globe.TryComputeVisibleBounds(vw, vh, out VisibleSurfaceBounds vis);
                        double lonSpan = vis.EastLongitudeDegrees - vis.WestLongitudeDegrees;
                        double latSpan = vis.NorthLatitudeDegrees - vis.SouthLatitudeDegrees;
                        log.Add($"ScaleCheck[{name}] req=1:{sc:F0} screenX=1:{sx:F1}({mppX:F4}m/DIP) screenY=1:{sy:F1}({mppY:F4}m/DIP) " +
                                $"sdk=1:{p.EffectiveDisplayScale:F1}({p.GroundMetersPerPixel:F4}m/texel) fb={p.FallbackCount} span=({lonSpan:F5}x{latSpan:F5}) ms={sw.Elapsed.TotalMilliseconds:F1}");

                        if (captureDir is not null &&
                            ((name == "busan" && sc is 175000.0 or 50000.0 or 10000.0) ||
                             (name == "westcoast" && sc is 175000.0 or 50000.0) ||
                             (name == "busan_buoy" && sc is 500.0 or 100.0)))
                        {
                            var bmp = window.RenderFullWindowBitmap((int)window.Width, (int)window.Height);
                            SavePng(bmp, Path.Combine(captureDir, $"global_{name}_m0_1to{sc:F0}.png"));
                        }
                    }
                }

                // 2. DisplayMode=1 (StandardDisplay) & DisplayMode=2 (OtherInformation) Busan 1:175,000 + Buoy 1:100
                foreach (uint dm in new[] { 1u, 2u })
                {
                    await window.SetDisplayModeAsync(dm);
                    window.Globe.FocusOnScale(129.08, 35.05, 175000.0, vw, vh, 0.0);
                    window.UpdateCameraStatus();
                    if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                        throw new InvalidOperationException($"Busan mode={dm} 실패");
                    await WaitNextRenderedFrameAsync();
                    if (captureDir is not null)
                    {
                        SavePng(window.RenderFullWindowBitmap((int)window.Width, (int)window.Height),
                            Path.Combine(captureDir, $"global_busan_mode{dm}_1to175000.png"));
                    }
                }

                // Buoy at 1:100 in mode 1 (buoys visible!)
                await window.SetDisplayModeAsync(1u);
                window.Globe.FocusOnScale(128.90000, 34.76667, 100.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException("Buoy 1:100 mode1 실패");
                await WaitNextRenderedFrameAsync();
                RenderPatchData buoyP = window.LastRenderPatch!;
                var (bMppX, bSx, _, _) = window.Globe.ComputeCenterHorizontalAndVerticalScale(vw, vh);
                log.Add($"BuoyMaxZoom(mode=1): screen=1:{bSx:F1}({bMppX:F4}m/DIP) sdk=1:{buoyP.EffectiveDisplayScale:F1}({buoyP.GroundMetersPerPixel:F4}m/texel) fb={buoyP.FallbackCount}");
                if (captureDir is not null)
                    SavePng(window.RenderFullWindowBitmap((int)window.Width, (int)window.Height), Path.Combine(captureDir, "global_busan_buoy_m1_1to100.png"));

                // 3. Real-window Pan 30x frame timing (NO bitmap capture in loop!)
                window.Globe.FocusOnScale(129.08, 35.05, 175000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                var panFrameTimes = new List<double>();
                for (int i = 0; i < 30; i++)
                {
                    var swFrame = System.Diagnostics.Stopwatch.StartNew();
                    window.Globe.Orbit((i % 2 == 0) ? 4 : -4, 0);
                    window.UpdateCameraStatus();
                    await WaitNextRenderedFrameAsync();
                    swFrame.Stop();
                    panFrameTimes.Add(swFrame.Elapsed.TotalMilliseconds);
                }
                panFrameTimes.Sort();
                double panAvg = panFrameTimes.Average();
                double panP95 = panFrameTimes[(int)(panFrameTimes.Count * 0.95) - 1];
                var swPanSharp = System.Diagnostics.Stopwatch.StartNew();
                bool panHit = await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh);
                swPanSharp.Stop();
                log.Add($"RealFramePan(30x): avgMs={panAvg:F2} p95Ms={panP95:F2} sharpHit={panHit} sharpCompleteMs={swPanSharp.Elapsed.TotalMilliseconds:F2}");

                // 4. Real-window Zoom frame timing + sharp chart completion
                var cursor = new Point(vw * 0.4, vh * 0.4);
                var swZoomFrame = System.Diagnostics.Stopwatch.StartNew();
                window.Globe.ZoomAt(120, cursor, vw, vh);
                window.UpdateCameraStatus();
                await WaitNextRenderedFrameAsync();
                swZoomFrame.Stop();
                var swZoomSharp = System.Diagnostics.Stopwatch.StartNew();
                bool zoomOk = await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();
                swZoomSharp.Stop();
                log.Add($"RealFrameZoom: frameMs={swZoomFrame.Elapsed.TotalMilliseconds:F2} sharpOk={zoomOk} sharpCompleteMs={swZoomSharp.Elapsed.TotalMilliseconds:F1}");

                // 5. 45/60 deg tilt + click buoy & sounding
                foreach (double tilt in new[] { 45.0, 60.0 })
                {
                    window.Globe.FocusOnScale(129.08, 35.05, 50000.0, vw, vh, tilt);
                    window.UpdateCameraStatus();
                    if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true))
                        throw new InvalidOperationException($"Tilt {tilt} 실패");
                    await WaitNextRenderedFrameAsync();
                    var (tmX, tsX, tmY, tsY) = window.Globe.ComputeCenterHorizontalAndVerticalScale(vw, vh);
                    log.Add($"Tilt({tilt:F0}): centerX=1:{tsX:F0}({tmX:F2}m/DIP) centerY=1:{tsY:F0}({tmY:F2}m/DIP) sdk=1:{window.LastRenderPatch!.EffectiveDisplayScale:F0}");
                }

                // Buoy click & sounding check at 128.90000, 34.76667
                window.Globe.FocusOnScale(128.90000, 34.76667, 25000.0, vw, vh, 45.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();
                if (window.Globe.TryProjectGeoToViewportDip(128.90000, 34.76667, EncLayerBuilder.BuoyPickRadius, vw, vh, out Point bDip))
                {
                    await window.InspectAtViewportDipAsync(bDip, vw, vh);
                    log.Add($"BuoyClickCheck: buoy={(window.SelectedBuoy is not null)} sounding={(window.LastSounding is not null)} summary=[{window.CurrentInspectionStatus}]");
                }

                proc.Refresh();
                log.Add($"FinalPeakMB={proc.PeakWorkingSet64 / (1024.0 * 1024.0):F1}");

                if (captureDir is not null)
                    File.WriteAllLines(Path.Combine(captureDir, "stage52-smoke-report.txt"), log);
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage52-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeStage53Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage53 <settings> [captureDir]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var window = new MainWindow(settings, autoLoadChart: false)
            {
                Width = 1206,
                Height = 813,
                Left = 40,
                Top = 40,
                WindowStartupLocation = WindowStartupLocation.Manual
            };

            try
            {
                window.Show();
                await WaitNextRenderedFrameAsync();
                double vw = window.GlobeSurface.ActualWidth > 1 ? window.GlobeSurface.ActualWidth : 1190.0;
                double vh = window.GlobeSurface.ActualHeight > 1 ? window.GlobeSurface.ActualHeight : 730.0;
                log.Add($"Window={window.Width}x{window.Height} Viewport={vw:F1}x{vh:F1}");

                // Path A: Direct entry at 128.0657E, 34.8811N, 1:930,000, tilt 0
                window.Globe.FocusOnScale(128.0657, 34.8811, 930000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"Direct 930k failed: {window.CurrentSdkStatus}");
                await WaitNextRenderedFrameAsync();

                DumpStage53State(window, "Direct_930k", vw, vh, log, captureDir);

                // Path B: Start at Busan 1:175,000, then pan/zoom to 128.0657E, 34.8811N, 1:930,000 (normal refresh, forceReload=false)
                window.Globe.FocusOnScale(129.08, 35.05, 175000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                window.Globe.FocusOnScale(128.0657, 34.8811, 930000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                DumpStage53State(window, "BusanTo930k_Normal", vw, vh, log, captureDir);

                // Path C: West (126.8E, 34.88N, 1:930k) -> East Pan to (128.0657E, 34.8811N, 1:930k) (normal refresh)
                window.Globe.FocusOnScale(126.80, 34.88, 930000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                window.Globe.FocusOnScale(128.0657, 34.8811, 930000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                DumpStage53State(window, "WestTo930k_Normal", vw, vh, log, captureDir);

                // Path D: 45 deg tilt at 128.0657E, 34.8811N, 1:930k
                window.Globe.FocusOnScale(128.0657, 34.8811, 930000.0, vw, vh, 45.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();
                DumpStage53State(window, "Tilt45_930k", vw, vh, log, captureDir);

                if (captureDir is not null)
                    File.WriteAllLines(Path.Combine(captureDir, "stage53-smoke-report.txt"), log);
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage53-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeStage54Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage54 <settings> [captureDir]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var window = new MainWindow(settings, autoLoadChart: false)
            {
                Width = 1206,
                Height = 813,
                Left = 40,
                Top = 40,
                WindowStartupLocation = WindowStartupLocation.Manual
            };

            try
            {
                window.Show();
                await WaitNextRenderedFrameAsync();
                double vw = window.GlobeSurface.ActualWidth > 1 ? window.GlobeSurface.ActualWidth : 1190.0;
                double vh = window.GlobeSurface.ActualHeight > 1 ? window.GlobeSurface.ActualHeight : 701.0;
                log.Add($"Window={window.Width}x{window.Height} Viewport={vw:F1}x{vh:F1}");

                // 1. Direct entry at 128.0397E, 34.9258N, 1:7,190,000
                window.Globe.FocusOnScale(128.0397, 34.9258, 7190000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"Direct 7190k failed: {window.CurrentSdkStatus}");
                await WaitNextRenderedFrameAsync();
                DumpStage53State(window, "Direct_7190k", vw, vh, log, captureDir);
                if (!window.CurrentScene!.Cells.Any(c => c.DatasetId.Contains("101KR001G0000", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Direct_7190k missing 101KR001G0000");

                // 2. Busan 1:175,000 -> Zoom out to 1:7,190,000
                window.Globe.FocusOnScale(129.08, 35.05, 175000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                window.Globe.FocusOnScale(128.0397, 34.9258, 7190000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();
                DumpStage53State(window, "BusanZoomOut_7190k", vw, vh, log, captureDir);
                if (!window.CurrentScene!.Cells.Any(c => c.DatasetId.Contains("101KR001G0000", StringComparison.Ordinal)))
                    throw new InvalidOperationException("BusanZoomOut_7190k missing 101KR001G0000");

                // 3. 5.3 coord 1:930,000 -> Zoom out to 1:7,190,000
                window.Globe.FocusOnScale(128.0657, 34.8811, 930000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                window.Globe.FocusOnScale(128.0397, 34.9258, 7190000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();
                DumpStage53State(window, "From930kZoomOut_7190k", vw, vh, log, captureDir);

                // 4. West (124.0E) -> East (128.0397E) pan at 1:7,190,000
                window.Globe.FocusOnScale(124.0, 34.9258, 7190000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();

                window.Globe.FocusOnScale(128.0397, 34.9258, 7190000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();
                DumpStage53State(window, "WestPan_7190k", vw, vh, log, captureDir);
                if (!window.CurrentScene!.Cells.Any(c => c.DatasetId.Contains("101KR001G0000", StringComparison.Ordinal)))
                    throw new InvalidOperationException("WestPan_7190k missing 101KR001G0000");

                // 5. 45 deg tilt at 1:3,500,000 (광역 기울임에서 개요 임계 이내 확인)
                window.Globe.FocusOnScale(128.0397, 34.9258, 3500000.0, vw, vh, 45.0);
                window.UpdateCameraStatus();
                await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true);
                await WaitNextRenderedFrameAsync();
                DumpStage53State(window, "Tilt45_3500k", vw, vh, log, captureDir);

                if (captureDir is not null)
                    File.WriteAllLines(Path.Combine(captureDir, "stage54-smoke-report.txt"), log);
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage54-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private async Task RunSmokeStage55Async(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (args.Length is < 2 or > 3)
                throw new ArgumentException("--smoke-stage55 <settings> [captureDir]");

            GlobalSettings settings = GlobalSettings.Read(args[1]);
            string? captureDir = args.Length == 3 ? args[2] : null;
            if (captureDir is not null)
                Directory.CreateDirectory(captureDir);

            var log = new List<string>();
            var window = new MainWindow(settings, autoLoadChart: false)
            {
                Width = 1206,
                Height = 813,
                Left = 40,
                Top = 40,
                WindowStartupLocation = WindowStartupLocation.Manual
            };

            try
            {
                window.Show();
                await WaitNextRenderedFrameAsync();
                double vw = window.GlobeSurface.ActualWidth > 1 ? window.GlobeSurface.ActualWidth : 1190.0;
                double vh = window.GlobeSurface.ActualHeight > 1 ? window.GlobeSurface.ActualHeight : 701.0;

                // 1. Wide 1:7,190,000 across DisplayMode 0, 1, 2 (must switch raster without full Exchange reload!)
                window.Globe.FocusOnScale(128.0397, 34.9258, 7190000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"Wide 7190k load failed: {window.CurrentSdkStatus}");
                await WaitNextRenderedFrameAsync();

                foreach (uint mode in new[] { 0u, 1u, 2u })
                {
                    var swMode = System.Diagnostics.Stopwatch.StartNew();
                    await window.SetDisplayModeAsync(mode);
                    await WaitNextRenderedFrameAsync();
                    swMode.Stop();

                    if (window.CurrentDisplayMode != mode)
                        throw new InvalidOperationException($"DisplayMode={mode} 반영 실패: actual={window.CurrentDisplayMode} ({window.LastLoadTelemetrySummary})");
                    bool menuOk = (mode == 0 && window.DisplayModeBaseItem.IsChecked && !window.DisplayModeStandardItem.IsChecked && !window.DisplayModeOtherItem.IsChecked) ||
                                  (mode == 1 && !window.DisplayModeBaseItem.IsChecked && window.DisplayModeStandardItem.IsChecked && !window.DisplayModeOtherItem.IsChecked) ||
                                  (mode == 2 && !window.DisplayModeBaseItem.IsChecked && !window.DisplayModeStandardItem.IsChecked && window.DisplayModeOtherItem.IsChecked);
                    if (!menuOk)
                        throw new InvalidOperationException($"DisplayMode={mode} 메뉴 체크 상태 불일치");

                    RenderPatchData p = window.LastRenderPatch!;
                    log.Add($"Wide7190k[mode={mode}]: switchToFrameMs={swMode.Elapsed.TotalMilliseconds:F1} sdkRenderMs={p.RenderMilliseconds:F1} " +
                            $"cells={window.CurrentScene!.Cells.Count} hasG={window.CurrentScene.Cells.Any(c => c.DatasetId.Contains("101KR001G0000", StringComparison.Ordinal))} " +
                            $"sdkScale=1:{p.EffectiveDisplayScale:F0}");
                    if (captureDir is not null)
                        SavePng(window.RenderFullWindowBitmap((int)window.Width, (int)window.Height), Path.Combine(captureDir, $"global_wide_mode{mode}_7190k.png"));
                }

                // 2. Busan 1:175,000 -> Zoom IN to Busan Harbor 1:5,000 (forceReload=false) -> Level 6 (101KR006*) must auto-load!
                await window.SetDisplayModeAsync(1u);
                window.Globe.FocusOnScale(129.045, 35.100, 175000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: true, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"Busan 175k load failed: {window.CurrentSdkStatus} | {window.LastLoadTelemetrySummary}");
                await WaitNextRenderedFrameAsync();
                var busan175Cells = window.CurrentScene!.Cells.Select(c => c.DatasetId.Split(':').Last()).ToList();
                log.Add($"Busan175k: cells=[{string.Join(", ", busan175Cells)}]");

                window.Globe.FocusOnScale(129.045, 35.100, 5000.0, vw, vh, 0.0);
                window.UpdateCameraStatus();
                var swL6 = System.Diagnostics.Stopwatch.StartNew();
                if (!await window.RefreshExchangeSceneForCurrentViewAsync(vw, vh, forceReload: false, renderPortrayalPatch: true))
                    throw new InvalidOperationException($"Busan Harbor 1:5,000 zoom-in failed: {window.CurrentSdkStatus} | {window.LastLoadTelemetrySummary}");
                await WaitNextRenderedFrameAsync();
                swL6.Stop();
                var l6Cells = window.CurrentScene!.Cells.Select(c => c.DatasetId.Split(':').Last()).ToList();
                bool hasLevel6 = l6Cells.Any(c => c.StartsWith("101KR006", StringComparison.Ordinal));
                if (!hasLevel6)
                    throw new InvalidOperationException($"레벨 6(101KR006*) 자동 로드 실패: [{string.Join(", ", l6Cells)}]");
                RenderPatchData l6Patch = window.LastRenderPatch!;
                log.Add($"BusanHarbor_ZoomIn_5k: ms={swL6.Elapsed.TotalMilliseconds:F1} hasLevel6={hasLevel6} sdkScale=1:{l6Patch.EffectiveDisplayScale:F0} " +
                        $"patch={l6Patch.Width}x{l6Patch.Height} cells=[{string.Join(", ", l6Cells)}]");
                if (captureDir is not null)
                    SavePng(window.RenderFullWindowBitmap((int)window.Width, (int)window.Height), Path.Combine(captureDir, "global_busan_harbor_L6_1to5000.png"));

                if (captureDir is not null)
                    File.WriteAllLines(Path.Combine(captureDir, "stage55-smoke-report.txt"), log);
            }
            finally
            {
                window.Close();
            }

            Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "S100Viewer-Global-smoke-stage55-error.txt"), error.ToString());
            Shutdown(1);
        }
    }

    private static void DumpStage53State(
        MainWindow window,
        string tag,
        double vw,
        double vh,
        List<string> log,
        string? captureDir)
    {
        RenderPatchData patch = window.LastRenderPatch!;
        S101ChartScene scene = window.CurrentScene!;
        var covs = scene.Objects
            .Where(o => o.GeometryStatus == S101GeometryStatus.Resolved &&
                        string.Equals(o.FeatureCode, "DataCoverage", StringComparison.Ordinal))
            .ToList();

        window.Globe.TryComputeVisibleBounds(vw, vh, out VisibleSurfaceBounds vis);
        log.Add($"[{tag}] vis=({vis.WestLongitudeDegrees:F4},{vis.SouthLatitudeDegrees:F4},{vis.EastLongitudeDegrees:F4},{vis.NorthLatitudeDegrees:F4}) " +
                $"eff=({patch.EffectiveBounds.WestLongitudeDegrees:F4},{patch.EffectiveBounds.SouthLatitudeDegrees:F4},{patch.EffectiveBounds.EastLongitudeDegrees:F4},{patch.EffectiveBounds.NorthLatitudeDegrees:F4}) " +
                $"sdkScale=1:{patch.EffectiveDisplayScale:F0} cells={scene.Cells.Count} covPolys={covs.Count}");
        log.Add($"[{tag}] status={window.CurrentSdkStatus}");
        log.Add($"[{tag}] telemetry={window.LastLoadTelemetrySummary}");
        log.Add($"[{tag}] committedCells=[{string.Join(", ", scene.Cells.Select(c => c.DatasetId.Split(':').Last()))}]");
        log.Add($"[{tag}] covCells=[{string.Join(", ", covs.Select(c => $"{c.DatasetId.Split(':').Last()}#{c.SourceFeatureId}(pts={c.Parts.Sum(p => p.Coordinates.Count)})"))}]");

        // Sample alpha at left (x=0.25) and right (x=0.75, 0.85) on planar masked bitmap and pre-mask BGRA
        if (window.LastPlanarBitmap is BitmapSource maskedBmp)
        {
            int stride = maskedBmp.PixelWidth * 4;
            byte[] maskedPx = new byte[maskedBmp.PixelHeight * stride];
            maskedBmp.CopyPixels(maskedPx, stride, 0);

            foreach (double fx in new[] { 0.25, 0.50, 0.75, 0.85 })
            {
                int px = Math.Clamp((int)(patch.Width * fx), 0, patch.Width - 1);
                int py = patch.Height / 2;
                int off = (py * patch.Width + px) * 4;
                byte preB = patch.BgraPixels[off], preG = patch.BgraPixels[off + 1], preR = patch.BgraPixels[off + 2], preA = patch.BgraPixels[off + 3];
                byte mB = maskedPx[off], mG = maskedPx[off + 1], mR = maskedPx[off + 2], mA = maskedPx[off + 3];
                log.Add($"[{tag}] sample(x={fx:F2}): pre=({preR},{preG},{preB},a={preA}) masked=({mR},{mG},{mB},a={mA})");
            }

            if (captureDir is not null)
            {
                var preBmp = BitmapSource.Create(patch.Width, patch.Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, patch.BgraPixels, patch.Width * 4);
                preBmp.Freeze();
                SavePng(preBmp, Path.Combine(captureDir, $"{tag}_1_preMask.png"));
                SavePng(maskedBmp, Path.Combine(captureDir, $"{tag}_2_masked.png"));
                SavePng(window.RenderFullWindowBitmap((int)window.Width, (int)window.Height), Path.Combine(captureDir, $"{tag}_3_final.png"));
            }
        }
    }
}
