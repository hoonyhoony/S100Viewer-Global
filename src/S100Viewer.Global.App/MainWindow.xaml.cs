using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using S100Viewer.Global.NexoraInterop;

namespace S100Viewer.Global.App;

internal enum S101LoadMode
{
    SingleCell,
    ExchangeSet,
}

public partial class MainWindow : Window
{
    internal const double ClickDragThresholdDip = 5.0;
    internal const double BuoyPickThresholdDip = 18.0;
    internal const double DefaultSoundingSearchRadiusMeters = 10_000.0;
    internal const uint DefaultExchangeMaxCells = 6;

    private readonly GlobeScene _globe;
    private readonly DispatcherTimer _exchangeReloadTimer;
    private Point _previous;
    private Point _leftDownPos;
    private bool _leftDragged;
    private bool _isRightTilting;
    private bool _updatingTiltUi;
    private bool _isClosing;

    private NexoraChartSession? _nexoraSession;
    private string? _activeLibraryPath;
    private S101Settings _activeS101;
    private S101LoadMode _loadMode;
    private S101ChartScene? _currentScene;
    private IReadOnlyList<BuoyPickTarget> _buoyTargets = Array.Empty<BuoyPickTarget>();
    private BuoyPickTarget? _selectedBuoy;
    private SoundingObservation? _lastSounding;
    private long _sceneGeneration;
    private long _soundingRequestId;
    private bool _isLoadingChart;
    private bool _pendingExchangeReload;
    private CancellationTokenSource? _exchangeCts;
    private VisibleSurfaceBounds? _lastLoadedSelectionBounds;
    private int _lastLoadedScaleBand;

    internal GlobalSettings Settings { get; }
    internal GlobeScene Globe => _globe;
    internal S101LoadMode LoadMode => _loadMode;
    internal S101ChartScene? CurrentScene => _currentScene;
    internal BuoyPickTarget? SelectedBuoy => _selectedBuoy;
    internal SoundingObservation? LastSounding => _lastSounding;
    internal string CurrentSdkStatus => SdkStatus.Text;
    internal string CurrentSettingsStatus => SettingsStatus.Text;
    internal string CurrentInspectionStatus => InspectionStatus.Text;

    internal MainWindow(
        GlobalSettings settings,
        string? settingsError = null,
        bool autoLoadChart = true,
        string? texturePackUri = null)
    {
        Settings = settings;
        _activeS101 = settings.S101;
        _loadMode = settings.S101.SingleChart is null && settings.S101.BaseSource is not null
            ? S101LoadMode.ExchangeSet
            : S101LoadMode.SingleCell;

        _globe = new GlobeScene(settings.Viewer, texturePackUri);
        InitializeComponent();

        _exchangeReloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _exchangeReloadTimer.Tick += async (_, _) =>
        {
            _exchangeReloadTimer.Stop();
            if (!_isClosing && _loadMode == S101LoadMode.ExchangeSet)
                await RefreshExchangeSceneForCurrentViewAsync(GlobeSurface.ActualWidth, GlobeSurface.ActualHeight);
        };

        GlobeViewport.Camera = _globe.Camera;
        GlobeViewport.Children.Add(_globe.Visual);
        GlobeViewport.Children.Add(_globe.EncVisual);
        GlobeViewport.Children.Add(_globe.SelectionVisual);
        UpdateCameraStatus();
        UpdateModeUi(settingsError);
        TextureStatus.Text = _globe.UsedFallbackTexture
            ? $"NASA Blue Marble (폴백 {_globe.TextureWidth}×{_globe.TextureHeight} · {_globe.TextureFallbackReason})"
            : $"NASA Blue Marble · {_globe.TextureWidth}×{_globe.TextureHeight} ({_globe.TextureDecodeMilliseconds:F0}ms)";

        if (File.Exists(App.BundledNexoraPath))
            InitializeSdkSession(App.BundledNexoraPath);

        if (autoLoadChart && (_activeS101.Protected ||
            (_loadMode == S101LoadMode.SingleCell && _activeS101.SingleChart is not null) ||
            (_loadMode == S101LoadMode.ExchangeSet && _activeS101.BaseSource is not null)))
        {
            Loaded += async (_, _) =>
            {
                if (_loadMode == S101LoadMode.ExchangeSet)
                    await RefreshExchangeSceneForCurrentViewAsync(GlobeSurface.ActualWidth, GlobeSurface.ActualHeight, forceReload: true);
                else
                    await LoadChartAsync(_activeS101, focusAfterLoad: true);
            };
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        _exchangeReloadTimer.Stop();
        _exchangeCts?.Cancel();
        _exchangeCts?.Dispose();
        _exchangeCts = null;
        _sceneGeneration++;
        _soundingRequestId++;
        _nexoraSession?.Dispose();
        _nexoraSession = null;
        base.OnClosed(e);
    }

    private void UpdateModeUi(string? settingsError = null)
    {
        ModeToggleButton.Content = _loadMode == S101LoadMode.ExchangeSet ? "모드: 다중 셀(Exchange)" : "모드: 단일 셀";
        ModeToggleButton.IsEnabled = _activeS101.BaseSource is not null || _activeS101.SingleChart is not null;

        if (settingsError is not null)
        {
            SettingsStatus.Text = $"설정 읽기 실패 · {settingsError} · 기본 카메라 적용";
        }
        else if (_loadMode == S101LoadMode.ExchangeSet)
        {
            string prefix = _activeS101.Protected ? "[보호 다중 셀 모드]" : "[다중 셀 모드]";
            string baseName = _activeS101.BaseSource is not null ? Path.GetFileName(_activeS101.BaseSource) : "미지정";
            string updName = _activeS101.UpdateSource is not null ? $" + Update({Path.GetFileName(_activeS101.UpdateSource)})" : "";
            SettingsStatus.Text = $"{prefix} Base: {baseName}{updName}";
        }
        else if (_activeS101.Protected)
        {
            SettingsStatus.Text = "보호 S-101 단일 셀은 미지원 · S101_data_root(Exchange Set)를 지정하세요.";
        }
        else if (_activeS101.SingleChart is not null)
        {
            SettingsStatus.Text = $"[단일 셀 모드] {Path.GetFileName(_activeS101.SingleChart)}";
        }
        else
        {
            SettingsStatus.Text = "실행 파일 옆 S100Viewer-Global.settings";
        }
    }

    private async void ToggleS101Mode(object sender, RoutedEventArgs e)
    {
        if (_loadMode == S101LoadMode.SingleCell && _activeS101.BaseSource is null)
        {
            SdkStatus.Text = "경로 오류 · S101_data_root가 설정되지 않았습니다.";
            return;
        }
        if (_loadMode == S101LoadMode.ExchangeSet && _activeS101.SingleChart is null)
        {
            SdkStatus.Text = "경로 오류 · S101_chart가 설정되지 않았습니다.";
            return;
        }

        _loadMode = _loadMode == S101LoadMode.SingleCell ? S101LoadMode.ExchangeSet : S101LoadMode.SingleCell;
        _lastLoadedSelectionBounds = null;
        UpdateModeUi();

        if (_loadMode == S101LoadMode.ExchangeSet)
            await RefreshExchangeSceneForCurrentViewAsync(GlobeSurface.ActualWidth, GlobeSurface.ActualHeight, forceReload: true);
        else
            await LoadChartAsync(_activeS101, focusAfterLoad: true);
    }

    private void ScheduleExchangeReloadIfActive()
    {
        if (_loadMode != S101LoadMode.ExchangeSet || _isClosing)
            return;

        _exchangeReloadTimer.Stop();
        _exchangeReloadTimer.Start();
    }

    private void ResetView(object sender, RoutedEventArgs e)
    {
        _globe.Reset();
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
    }

    private void ResetTilt(object sender, RoutedEventArgs e)
    {
        _globe.SetTilt(0.0);
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
    }

    private void TiltSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingTiltUi || _globe is null)
            return;
        _globe.SetTilt(e.NewValue);
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
    }

    private void FocusChartView(object sender, RoutedEventArgs e)
    {
        if (_currentScene?.Bounds is not { } bounds)
            return;

        _globe.FocusOn(bounds.CenterLongitudeDegrees, bounds.CenterLatitudeDegrees, 1.18);
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
    }

    private void BeginOrbit(object sender, MouseButtonEventArgs e)
    {
        _previous = e.GetPosition(GlobeSurface);
        _leftDownPos = _previous;
        _leftDragged = false;
        GlobeSurface.CaptureMouse();
    }

    private async void EndOrbit(object sender, MouseButtonEventArgs e)
    {
        if (GlobeSurface.IsMouseCaptured)
            GlobeSurface.ReleaseMouseCapture();

        Point releasePos = e.GetPosition(GlobeSurface);
        if (!_leftDragged && (releasePos - _leftDownPos).Length < ClickDragThresholdDip)
            await InspectAtViewportDipAsync(releasePos, GlobeSurface.ActualWidth, GlobeSurface.ActualHeight);
        else if (_leftDragged)
            ScheduleExchangeReloadIfActive();
    }

    private void BeginTiltDrag(object sender, MouseButtonEventArgs e)
    {
        _previous = e.GetPosition(GlobeSurface);
        _isRightTilting = true;
        GlobeSurface.CaptureMouse();
    }

    private void EndTiltDrag(object sender, MouseButtonEventArgs e)
    {
        _isRightTilting = false;
        if (GlobeSurface.IsMouseCaptured)
            GlobeSurface.ReleaseMouseCapture();
        ScheduleExchangeReloadIfActive();
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (!GlobeSurface.IsMouseCaptured)
            return;

        Point current = e.GetPosition(GlobeSurface);
        double dx = current.X - _previous.X;
        double dy = current.Y - _previous.Y;
        _previous = current;

        if (_isRightTilting && e.RightButton == MouseButtonState.Pressed)
        {
            _globe.AdjustTilt(-dy * 0.25);
            UpdateCameraStatus();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_leftDragged && (current - _leftDownPos).Length >= ClickDragThresholdDip)
                _leftDragged = true;

            if (_leftDragged)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                    _globe.AdjustTilt(-dy * 0.25);
                else
                    _globe.Orbit(dx, dy);
                UpdateCameraStatus();
            }
        }
    }

    private void Zoom(object sender, MouseWheelEventArgs e)
    {
        _globe.Zoom(e.Delta);
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
        e.Handled = true;
    }

    private void UpdateCameraStatus()
    {
        CameraStatus.Text =
            $"중심 경도 {_globe.Longitude:F2}° · 위도 {_globe.Latitude:F2}° · 거리 {_globe.Distance:F2}R · 기울기 {_globe.TiltDegrees:F1}°";

        _updatingTiltUi = true;
        TiltSlider.Value = _globe.TiltDegrees;
        TiltValueText.Text = $"{_globe.TiltDegrees:F0}°";
        _updatingTiltUi = false;
    }

    internal async Task InspectAtViewportDipAsync(Point viewportDip, double viewportWidth, double viewportHeight)
    {
        long gen = _sceneGeneration;
        long reqId = ++_soundingRequestId;

        if (!_globe.TryPickSurfaceGeo(viewportDip, viewportWidth, viewportHeight, out double clickLon, out double clickLat))
        {
            _selectedBuoy = null;
            _lastSounding = null;
            UpdateHighlightVisual();
            InspectionStatus.Text = "우주/빈 영역 클릭 · 지표 교차 없음 (선택 해제)";
            return;
        }

        BuoyPickTarget? pickedBuoy = FindNearestVisibleBuoy(viewportDip, viewportWidth, viewportHeight);
        _selectedBuoy = pickedBuoy;
        _lastSounding = null;
        UpdateHighlightVisual();

        string buoySummary = pickedBuoy is not null
            ? FormatBuoySummary(pickedBuoy)
            : "부표 미선택";

        if (_currentScene is null || _nexoraSession is null)
        {
            InspectionStatus.Text = $"{buoySummary} · 클릭 위치 ({clickLon:F5}°, {clickLat:F5}°) · 열린 해도 없음";
            return;
        }

        InspectionStatus.Text = $"{buoySummary} · 클릭 ({clickLon:F5}°, {clickLat:F5}°) · 측심점 조회 중...";

        try
        {
            SoundingObservation? sounding = await _nexoraSession.FindNearestSoundingAsync(
                clickLon, clickLat, DefaultSoundingSearchRadiusMeters);

            if (_isClosing || gen != _sceneGeneration || reqId != _soundingRequestId)
                return;

            _lastSounding = sounding;
            UpdateHighlightVisual();

            if (sounding is null)
            {
                InspectionStatus.Text =
                    $"{buoySummary} · 클릭 ({clickLon:F5}°, {clickLat:F5}°) · 반경 {DefaultSoundingSearchRadiusMeters / 1000.0:F0} km 내 측심점 없음";
            }
            else
            {
                InspectionStatus.Text =
                    $"{buoySummary} | 관측 측심점(보간·통항 판정 아님): 수심 {sounding.DepthMeters:F1}m · " +
                    $"좌표 ({sounding.LongitudeDegrees:F5}°, {sounding.LatitudeDegrees:F5}°) · " +
                    $"거리 {sounding.DistanceMeters:F1}m · 출처 {sounding.DatasetId}";
            }
        }
        catch (Exception error) when (error is NexoraException or InvalidOperationException or ObjectDisposedException)
        {
            if (_isClosing || gen != _sceneGeneration || reqId != _soundingRequestId)
                return;
            InspectionStatus.Text = $"{buoySummary} · 측심점 조회 오류: {error.Message}";
        }
    }

    private BuoyPickTarget? FindNearestVisibleBuoy(Point clickDip, double viewportWidth, double viewportHeight)
    {
        if (_buoyTargets.Count == 0)
            return null;

        BuoyPickTarget? best = null;
        double bestScreenDist = double.PositiveInfinity;
        double bestCameraDistSq = double.PositiveInfinity;

        foreach (BuoyPickTarget target in _buoyTargets)
        {
            if (!_globe.TryProjectGeoToViewportDip(
                target.Position.LongitudeDegrees,
                target.Position.LatitudeDegrees,
                EncLayerBuilder.BuoyPickRadius,
                viewportWidth,
                viewportHeight,
                out Point buoyDip))
            {
                continue;
            }

            double screenDist = (buoyDip - clickDip).Length;
            if (screenDist > BuoyPickThresholdDip)
                continue;

            double camDistSq = (GlobeScene.SurfacePoint(
                target.Position.LongitudeDegrees,
                target.Position.LatitudeDegrees,
                EncLayerBuilder.BuoyPickRadius) - _globe.Camera.Position).LengthSquared;

            if (screenDist < bestScreenDist - 1e-6 ||
                (Math.Abs(screenDist - bestScreenDist) <= 1e-6 && camDistSq < bestCameraDistSq))
            {
                best = target;
                bestScreenDist = screenDist;
                bestCameraDistSq = camDistSq;
            }
        }

        return best;
    }

    private void UpdateHighlightVisual()
    {
        if (_selectedBuoy is null && _lastSounding is null)
        {
            _globe.SelectionVisual.Content = null;
            return;
        }

        GeoPoint? buoyPt = _selectedBuoy?.Position;
        GeoPoint? sndPt = _lastSounding is { } s
            ? new GeoPoint(s.LongitudeDegrees, s.LatitudeDegrees)
            : null;
        _globe.SelectionVisual.Content = EncLayerBuilder.BuildHighlightModel(buoyPt, sndPt);
    }

    private static string FormatBuoySummary(BuoyPickTarget target)
    {
        S101ChartObject obj = target.ChartObject;
        string name = string.IsNullOrWhiteSpace(obj.FeatureName) ? "(이름 없음)" : obj.FeatureName;
        return $"부표: {name} [{obj.FeatureCode}] · {obj.DatasetId} #{obj.SourceFeatureId} [p{target.PartIndex}:{target.PointIndex}] " +
               $"({target.Position.LongitudeDegrees:F6}°, {target.Position.LatitudeDegrees:F6}°)";
    }

    private void SelectSdk(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "NEXORA DLL 선택",
            Filter = "NEXORA SDK (NEXORA.dll)|NEXORA.dll",
            CheckFileExists = true,
            FileName = "NEXORA.dll"
        };
        if (dialog.ShowDialog(this) == true)
            InitializeSdkSession(dialog.FileName);
    }

    private async void SelectSingleChart(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "비보호 S-101 단일 셀(.000) 선택",
            Filter = "S-101 Dataset (*.000)|*.000|모든 파일 (*.*)|*.*",
            CheckFileExists = true
        };
        if (_activeS101.SingleChart is not null)
        {
            string? dir = Path.GetDirectoryName(_activeS101.SingleChart);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                dialog.InitialDirectory = dir;
        }

        if (dialog.ShowDialog(this) != true)
            return;

        _loadMode = S101LoadMode.SingleCell;
        _activeS101 = _activeS101 with { SingleChart = dialog.FileName, Protected = false };
        UpdateModeUi();
        await LoadChartAsync(_activeS101, focusAfterLoad: true);
    }

    private void InitializeSdkSession(string libraryPath)
    {
        try
        {
            _nexoraSession?.Dispose();
            _nexoraSession = null;
            _activeLibraryPath = null;

            var session = new NexoraChartSession(libraryPath);
            _nexoraSession = session;
            _activeLibraryPath = libraryPath;

            bool hasQueryCap = session.Capabilities.HasFlag(NexoraCapabilities.S101ChartQuery);
            SdkStatus.Text = hasQueryCap
                ? $"NEXORA {session.SdkVersion} · ABI {session.AbiVersion} 준비 완료 · 해도 미열림"
                : $"NEXORA {session.SdkVersion} · ABI {session.AbiVersion} · S101_CHART_QUERY 미지원";
        }
        catch (Exception error) when (error is ArgumentException or DllNotFoundException or
            BadImageFormatException or EntryPointNotFoundException or InvalidOperationException or NexoraException)
        {
            _nexoraSession?.Dispose();
            _nexoraSession = null;
            SdkStatus.Text = $"NEXORA 로드 실패 · {error.Message}";
        }
    }

    internal async Task<bool> RefreshExchangeSceneForCurrentViewAsync(
        double viewportWidth,
        double viewportHeight,
        bool forceReload = false,
        S101Settings? overrideSettings = null)
    {
        S101Settings s101 = overrideSettings ?? _activeS101;
        if (_isClosing)
            return false;

        if (!_globe.TryComputeVisibleBounds(viewportWidth, viewportHeight, out VisibleSurfaceBounds visible))
            return false;

        if (visible.IsGlobalOverview)
        {
            _exchangeCts?.Cancel();
            ClearVisualSceneOnly();
            _lastLoadedSelectionBounds = null;
            SdkStatus.Text = "다중 셀 대기(광역 개요) · 확대하면 해당 해역 셀을 자동 로드합니다";
            return false;
        }

        if (!forceReload &&
            _currentScene is not null &&
            _lastLoadedSelectionBounds is { } loadedBounds &&
            loadedBounds.Contains(visible) &&
            _lastLoadedScaleBand == visible.ScaleBand)
        {
            return true;
        }

        _exchangeCts?.Cancel();
        _exchangeCts?.Dispose();
        _exchangeCts = new CancellationTokenSource();
        CancellationToken ct = _exchangeCts.Token;

        if (_isLoadingChart)
        {
            _pendingExchangeReload = true;
            return false;
        }

        return await ExecuteExchangeLoadAsync(s101, visible, ct);
    }

    private async Task<bool> ExecuteExchangeLoadAsync(
        S101Settings s101,
        VisibleSurfaceBounds visible,
        CancellationToken ct)
    {
        _isLoadingChart = true;
        long gen = ++_sceneGeneration;
        _soundingRequestId++;

        try
        {
            if (_nexoraSession is null)
            {
                if (_activeLibraryPath is not null && File.Exists(_activeLibraryPath))
                    InitializeSdkSession(_activeLibraryPath);
                else if (File.Exists(App.BundledNexoraPath))
                    InitializeSdkSession(App.BundledNexoraPath);

                if (_nexoraSession is null)
                {
                    await ClearEncSceneAsync();
                    SdkStatus.Text = "SDK 로드 실패 · NEXORA.dll이 준비되지 않았습니다.";
                    return false;
                }
            }

            ProtectedExchangeOptions? protectedOpts = null;
            if (s101.Protected)
            {
                string? authError = ValidateProtectedExchangePaths(s101, out protectedOpts);
                if (authError is not null || protectedOpts is null)
                {
                    ClearVisualSceneOnly();
                    SdkStatus.Text = $"보호 인증 오류 · {authError}";
                    return false;
                }
            }

            string? pathError = ValidateExchangePaths(s101, out string? baseCatPath, out string? updCatPath);
            if (pathError is not null || baseCatPath is null)
            {
                string preserved = _currentScene is not null ? "이전 유효 장면 유지" : "표시 없음";
                SdkStatus.Text = $"다중 셀 경로 오류 · {pathError} · ({preserved})";
                return false;
            }

            VisibleSurfaceBounds selectionBounds = visible.Expand(0.20);
            NxGeoBounds selNx = NxGeoBounds.Create(
                selectionBounds.WestLongitudeDegrees,
                selectionBounds.SouthLatitudeDegrees,
                selectionBounds.EastLongitudeDegrees,
                selectionBounds.NorthLatitudeDegrees);
            NxGeoBounds qryNx = NxGeoBounds.Create(
                visible.WestLongitudeDegrees,
                visible.SouthLatitudeDegrees,
                visible.EastLongitudeDegrees,
                visible.NorthLatitudeDegrees);

            string regionNote = visible.CrossesAntimeridian
                ? " [날짜변경선 클램프]"
                : visible.NearPole
                    ? " [극지 클램프]"
                    : "";

            SdkStatus.Text = $"다중 셀 로딩 중 ({visible.WestLongitudeDegrees:F2}°~{visible.EastLongitudeDegrees:F2}°, " +
                             $"{visible.SouthLatitudeDegrees:F2}°~{visible.NorthLatitudeDegrees:F2}° · ~{visible.TargetGroundMetersPerPixel:F0}m/px)...";

            uint maxCells = _globe.Distance <= 1.08 ? 8u : DefaultExchangeMaxCells;
            NexoraExchangeSceneResponse response = await _nexoraSession.LoadExchangeSceneAndQueryAsync(
                s101.FeatureCatalogue!,
                s101.PortrayalCatalogue!,
                baseCatPath,
                updCatPath,
                selNx,
                qryNx,
                maxCells,
                protectedOpts,
                ct);

            if (_isClosing || ct.IsCancellationRequested || gen != _sceneGeneration)
                return false;

            if (!response.HasCells || response.RawObjectsJson is null)
            {
                ClearVisualSceneOnly();
                _lastLoadedSelectionBounds = selectionBounds;
                _lastLoadedScaleBand = visible.ScaleBand;
                SdkStatus.Text = $"다중 셀 · 해당 해역에 S-101 셀 없음 (지구본만 표시){regionNote}";
                return true;
            }

            S101ChartScene scene = await Task.Run(() => S101ChartQueryParser.Parse(response.RawObjectsJson), ct);
            S101SceneDiagnostics diag = S101SceneDiagnostics.Parse(response.RawSceneInfoJson);
            EncLayerBuildResult built = await Task.Run(() => EncLayerBuilder.Build(scene), ct);

            if (_isClosing || ct.IsCancellationRequested || gen != _sceneGeneration)
                return false;

            _currentScene = scene;
            _buoyTargets = built.BuoyTargets;
            _selectedBuoy = null;
            _lastSounding = null;
            _lastLoadedSelectionBounds = selectionBounds;
            _lastLoadedScaleBand = visible.ScaleBand;
            _globe.EncVisual.Content = built.Model;
            _globe.SelectionVisual.Content = null;
            FocusChartButton.IsEnabled = scene.Bounds is not null;
            InspectionStatus.Text = "지표를 클릭하면 부표 선택 및 반경 10 km 내 관측 측심점을 조회합니다.";

            string cellList = scene.Cells.Count > 0
                ? string.Join(", ", scene.Cells.Select(c => c.DatasetId))
                : $"{response.SelectedCells}개";
            var diagParts = new List<string>();
            if (response.ExcludedUnpermitted > 0 || diag.ExcludedBaseCells > 0)
                diagParts.Add($"미허가/제외 {Math.Max((int)response.ExcludedUnpermitted, diag.ExcludedBaseCells)}건");
            if (diag.WithheldUpdateChains > 0)
                diagParts.Add($"업데이트 보류 {diag.WithheldUpdateChains}건");
            if (diag.SkippedCells > 0)
                diagParts.Add($"건너뜀 {diag.SkippedCells}건");
            string diagNote = diagParts.Count > 0 ? $" · {string.Join(", ", diagParts)}" : "";
            string modeLabel = s101.Protected ? "보호 다중 셀" : "다중 셀";

            SdkStatus.Text =
                $"NEXORA {response.SdkVersion} · {modeLabel}({response.SelectedCells}개, 후보 {response.CandidateCellCount}개, 업데이트 {response.AppliedUpdates}건{diagNote}): " +
                $"{cellList} · 전체 {scene.Objects.Count}개 (해안선 {built.CoastlineCount}, 부표 {built.BuoyCount}){regionNote}";

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (NexoraException error) when (error.ResultCode == NexoraResult.Authorization)
        {
            if (_isClosing || gen != _sceneGeneration)
                return false;
            ClearVisualSceneOnly();
            SdkStatus.Text = $"보호 인증 오류 [Authorization] · {error.Message}";
            return false;
        }
        catch (NexoraException error) when (error.ResultCode == NexoraResult.SceneLimit)
        {
            if (_isClosing || gen != _sceneGeneration)
                return false;
            string preserved = _currentScene is not null ? "이전 유효 장면 유지" : "표시 없음";
            SdkStatus.Text = $"다중 셀 · 조회 상한 도달(65,536객체/64MiB 초과) · 더 확대하세요 ({preserved})";
            return false;
        }
        catch (Exception error) when (error is NexoraException or InvalidDataException or InvalidOperationException or IOException or ArgumentException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            if (_isClosing || gen != _sceneGeneration)
                return false;
            if (s101.Protected)
            {
                ClearVisualSceneOnly();
                SdkStatus.Text = $"보호 다중 셀 오류 · {error.Message}";
            }
            else
            {
                string preserved = _currentScene is not null ? "이전 유효 장면 유지" : "표시 없음";
                SdkStatus.Text = $"다중 셀 오류 · {error.Message} ({preserved})";
            }
            return false;
        }
        finally
        {
            _isLoadingChart = false;
            if (_pendingExchangeReload && !_isClosing && _loadMode == S101LoadMode.ExchangeSet)
            {
                _pendingExchangeReload = false;
                _ = Dispatcher.InvokeAsync(async () =>
                    await RefreshExchangeSceneForCurrentViewAsync(GlobeSurface.ActualWidth, GlobeSurface.ActualHeight, forceReload: true));
            }
        }
    }

    internal async Task<bool> LoadChartAsync(S101Settings s101, bool focusAfterLoad)
    {
        if (_isLoadingChart)
            return false;

        _isLoadingChart = true;
        _sceneGeneration++;
        _soundingRequestId++;
        try
        {
            if (s101.Protected)
            {
                await ClearEncSceneAsync();
                SdkStatus.Text = "보호 S-101(S101_protected=true)은 1~3단계에서 지원하지 않습니다.";
                return false;
            }

            if (_nexoraSession is null)
            {
                if (_activeLibraryPath is not null && File.Exists(_activeLibraryPath))
                    InitializeSdkSession(_activeLibraryPath);
                else if (File.Exists(App.BundledNexoraPath))
                    InitializeSdkSession(App.BundledNexoraPath);

                if (_nexoraSession is null)
                {
                    await ClearEncSceneAsync();
                    SdkStatus.Text = "SDK 로드 실패 · NEXORA.dll이 준비되지 않았습니다.";
                    return false;
                }
            }

            string? pathError = ValidateSingleChartPaths(s101);
            if (pathError is not null)
            {
                await ClearEncSceneAsync();
                SdkStatus.Text = $"경로 오류 · {pathError}";
                return false;
            }

            SdkStatus.Text = $"S-101 셀 여는 중: {Path.GetFileName(s101.SingleChart!)} ...";

            NexoraChartQueryResponse response = await _nexoraSession.OpenSingleChartAndQueryAsync(
                s101.FeatureCatalogue!,
                s101.PortrayalCatalogue!,
                s101.SingleChart!);

            S101ChartScene scene = await Task.Run(() => S101ChartQueryParser.Parse(response.RawJson));
            EncLayerBuildResult built = await Task.Run(() => EncLayerBuilder.Build(scene));

            _currentScene = scene;
            _buoyTargets = built.BuoyTargets;
            _selectedBuoy = null;
            _lastSounding = null;
            _lastLoadedSelectionBounds = null;
            _globe.EncVisual.Content = built.Model;
            _globe.SelectionVisual.Content = null;
            FocusChartButton.IsEnabled = scene.Bounds is not null;
            InspectionStatus.Text = "지표를 클릭하면 부표 선택 및 반경 10 km 내 관측 측심점을 조회합니다.";

            if (focusAfterLoad && scene.Bounds is { } bounds)
            {
                _globe.FocusOn(bounds.CenterLongitudeDegrees, bounds.CenterLatitudeDegrees, 1.18);
                UpdateCameraStatus();
            }

            string cellLabel = scene.Cells.Count > 0
                ? string.Join(", ", scene.Cells.Select(c => c.DatasetId))
                : Path.GetFileName(s101.SingleChart!);

            if (built.CoastlineCount == 0 && built.BuoyCount == 0)
            {
                SdkStatus.Text =
                    $"셀 {cellLabel} 열림 · 표시할 해안선/부표 없음 (전체 {scene.Objects.Count}개 · 미해석 {scene.UnavailableCount} · 비공간 {scene.NonSpatialCount})";
            }
            else
            {
                SdkStatus.Text =
                    $"NEXORA {response.SdkVersion} · 셀 {cellLabel} · 전체 {scene.Objects.Count}개 " +
                    $"(해안선 {built.CoastlineCount}, 부표 {built.BuoyCount} · 미해석 {scene.UnavailableCount}, 비공간 {scene.NonSpatialCount}) · 단순 지오메트리 표현";
            }

            return true;
        }
        catch (Exception error) when (error is NexoraException or InvalidDataException or InvalidOperationException or IOException)
        {
            await ClearEncSceneAsync();
            SdkStatus.Text = $"S-101 열기 실패 · {error.Message} · 기존 ENC 레이어 초기화됨";
            return false;
        }
        finally
        {
            _isLoadingChart = false;
        }
    }

    private void ClearVisualSceneOnly()
    {
        _sceneGeneration++;
        _soundingRequestId++;
        _currentScene = null;
        _buoyTargets = Array.Empty<BuoyPickTarget>();
        _selectedBuoy = null;
        _lastSounding = null;
        _globe.EncVisual.Content = null;
        _globe.SelectionVisual.Content = null;
        FocusChartButton.IsEnabled = false;
        InspectionStatus.Text = "지표를 클릭하면 부표 선택 및 반경 10 km 내 관측 측심점을 조회합니다.";
    }

    private async Task ClearEncSceneAsync()
    {
        ClearVisualSceneOnly();
        _lastLoadedSelectionBounds = null;
        if (_nexoraSession is not null)
        {
            try
            {
                await _nexoraSession.CloseChartAsync();
            }
            catch
            {
                // 닫기 실패 시에도 관리 모델과 화면 레이어는 초기화 상태를 유지한다.
            }
        }
    }

    private static string? ValidateSingleChartPaths(S101Settings s101)
    {
        if (string.IsNullOrWhiteSpace(s101.FeatureCatalogue))
            return "S101_feature_catalogue가 지정되지 않았습니다.";
        if (!File.Exists(s101.FeatureCatalogue))
            return $"FC 파일을 찾을 수 없습니다: {s101.FeatureCatalogue}";

        if (string.IsNullOrWhiteSpace(s101.PortrayalCatalogue))
            return "S101_portrayal_catalogue가 지정되지 않았습니다.";
        if (!File.Exists(s101.PortrayalCatalogue))
            return $"PC 파일을 찾을 수 없습니다: {s101.PortrayalCatalogue}";

        if (string.IsNullOrWhiteSpace(s101.SingleChart))
            return "S101_chart가 지정되지 않았습니다.";
        if (!File.Exists(s101.SingleChart))
            return $"해도 셀 파일을 찾을 수 없습니다: {s101.SingleChart}";

        return null;
    }

    private static string? ValidateExchangePaths(
        S101Settings s101,
        out string? baseCataloguePath,
        out string? updateCataloguePath)
    {
        baseCataloguePath = null;
        updateCataloguePath = null;

        if (string.IsNullOrWhiteSpace(s101.FeatureCatalogue))
            return "S101_feature_catalogue가 지정되지 않았습니다.";
        if (!File.Exists(s101.FeatureCatalogue))
            return $"FC 파일을 찾을 수 없습니다: {s101.FeatureCatalogue}";

        if (string.IsNullOrWhiteSpace(s101.PortrayalCatalogue))
            return "S101_portrayal_catalogue가 지정되지 않았습니다.";
        if (!File.Exists(s101.PortrayalCatalogue))
            return $"PC 파일을 찾을 수 없습니다: {s101.PortrayalCatalogue}";

        if (string.IsNullOrWhiteSpace(s101.BaseSource))
            return "S101_data_root가 지정되지 않았습니다.";
        baseCataloguePath = ResolveCataloguePath(s101.BaseSource);
        if (!File.Exists(baseCataloguePath))
            return $"Base CATALOG.XML을 찾을 수 없습니다: {baseCataloguePath}";

        if (!string.IsNullOrWhiteSpace(s101.UpdateSource))
        {
            updateCataloguePath = ResolveCataloguePath(s101.UpdateSource);
            if (!File.Exists(updateCataloguePath))
                return $"Update CATALOG.XML을 찾을 수 없습니다: {updateCataloguePath}";
        }

        return null;
    }

    private static string? ValidateProtectedExchangePaths(
        S101Settings s101,
        out ProtectedExchangeOptions? options)
    {
        options = null;
        if (string.IsNullOrWhiteSpace(s101.Permit))
            return "S101_permit이 지정되지 않았습니다.";
        if (!File.Exists(s101.Permit))
            return $"Permit 파일을 찾을 수 없습니다: {s101.Permit}";

        if (string.IsNullOrWhiteSpace(s101.PermitSignature))
            return "S101_permit_signature가 지정되지 않았습니다.";
        if (!File.Exists(s101.PermitSignature))
            return $"Permit 서명 파일을 찾을 수 없습니다: {s101.PermitSignature}";

        if (string.IsNullOrWhiteSpace(s101.TrustRoot))
            return "part15_trust_root가 지정되지 않았습니다.";
        if (!File.Exists(s101.TrustRoot))
            return $"신뢰 루트 인증서를 찾을 수 없습니다: {s101.TrustRoot}";

        if (string.IsNullOrWhiteSpace(s101.OemModule))
            return "S101_oem_module이 지정되지 않았습니다.";
        if (!File.Exists(s101.OemModule))
            return $"OEM 모듈 DLL을 찾을 수 없습니다: {s101.OemModule}";

        options = new ProtectedExchangeOptions(s101.Permit, s101.PermitSignature, s101.TrustRoot, s101.OemModule);
        return null;
    }

    private static string ResolveCataloguePath(string path) =>
        Directory.Exists(path) ? Path.Combine(path, "CATALOG.XML") : path;

    internal byte[] RenderViewportPixels(int width, int height)
    {
        var size = new Size(width, height);
        GlobeViewport.Measure(size);
        GlobeViewport.Arrange(new Rect(size));
        var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(GlobeViewport);
        var pixels = new byte[width * height * 4];
        frame.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    internal RenderTargetBitmap RenderViewportBitmap(int width, int height, double dpi = 96.0)
    {
        var size = new Size(width, height);
        GlobeViewport.Measure(size);
        GlobeViewport.Arrange(new Rect(size));
        int pixelW = (int)Math.Round(width * (dpi / 96.0));
        int pixelH = (int)Math.Round(height * (dpi / 96.0));
        var frame = new RenderTargetBitmap(pixelW, pixelH, dpi, dpi, PixelFormats.Pbgra32);
        frame.Render(GlobeViewport);
        return frame;
    }

    internal void CheckGlobe()
    {
        if (_globe.Longitude != Settings.Viewer.Longitude || _globe.Latitude != Settings.Viewer.Latitude
            || _globe.Distance != Settings.Viewer.Distance || _globe.TiltDegrees != 0.0)
            throw new InvalidOperationException("설정의 초기 카메라 위치가 적용되지 않았습니다.");

        if (_globe.TextureWidth is not (21600 or 5400) || GlobeViewport.Children.Count != 3)
            throw new InvalidOperationException("지구본 표면을 초기화하지 못했습니다.");

        double longitude = _globe.Longitude;
        double distance = _globe.Distance;
        _globe.Orbit(100, 0);
        _globe.Zoom(distance <= GlobeViewSettings.MinimumDistance ? -120 : 120);
        _globe.SetTilt(35.0);
        if (_globe.Longitude == longitude || _globe.Distance == distance || Math.Abs(_globe.TiltDegrees - 35.0) > 1e-6)
            throw new InvalidOperationException("지구본 회전·확대·기울이기가 적용되지 않았습니다.");
        _globe.Reset();

        byte[] pixels = RenderViewportPixels(480, 320);
        int centerAlpha = (160 * 480 + 240) * 4 + 3;
        if (pixels[centerAlpha] == 0)
            throw new InvalidOperationException("렌더된 프레임의 중심에 지구 표면이 없습니다.");
    }
}
