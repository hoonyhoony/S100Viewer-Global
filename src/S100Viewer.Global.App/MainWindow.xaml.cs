using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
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
    internal const uint DefaultExchangeMaxCells = 8;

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
    private Model3DGroup? _currentCurvedChartModel;
    private BitmapSource? _lastPlanarBitmap;
    private RenderPatchData? _lastRenderPatch;
    private IReadOnlyList<BuoyPickTarget> _buoyTargets = Array.Empty<BuoyPickTarget>();
    private BuoyPickTarget? _selectedBuoy;
    private SoundingObservation? _lastSounding;
    private long _sceneGeneration;
    private long _soundingRequestId;
    private bool _isLoadingChart;
    private bool _pendingExchangeReload;
    private CancellationTokenSource? _exchangeCts;
    private VisibleSurfaceBounds? _lastLoadedSelectionBounds;
    private VisibleSurfaceBounds? _lastLoadedVisibleBounds;
    private NxGeoBounds? _lastRenderedEffectiveBounds;
    private int _lastLoadedScaleBand;
    private int _lastRenderedScaleBand;
    private (int Width, int Height) _lastRenderedPatchSize;
    private Size _lastGlobeSurfaceSize;
    private Size _lastStarfieldSize;
    private bool _chartLayerVisible = true;
    private string _currentSdkStatusText = "";
    private string _lastInspectionSummary = "";
    private string _lastLoadTelemetrySummary = "";
    private S101SceneDiagnostics? _lastSceneDiagnostics;
    private string _preparedCacheStatusNote = "비활성";
    private readonly Dictionary<(string DatasetId, uint Edition, uint Updates), (NxGeoBounds QueriedBounds, List<S101ChartObject> Objects)> _verifiedCoverageCache = new();

    internal GlobalSettings Settings { get; }
    internal GlobeScene Globe => _globe;
    internal S101LoadMode LoadMode => _loadMode;
    internal S101ChartScene? CurrentScene => _currentScene;
    internal BuoyPickTarget? SelectedBuoy => _selectedBuoy;
    internal SoundingObservation? LastSounding => _lastSounding;
    internal BitmapSource? LastPlanarBitmap => _lastPlanarBitmap;
    internal RenderPatchData? LastRenderPatch => _lastRenderPatch;
    internal string CurrentSdkStatus => _currentSdkStatusText;
    internal string CurrentSettingsStatus => SettingsStatus.Text;
    internal string CurrentBottomStatus => BottomChartStatus.Text;
    internal string CurrentInspectionStatus => _lastInspectionSummary;
    internal string LastLoadTelemetrySummary => _lastLoadTelemetrySummary;
    internal S101SceneDiagnostics? LastSceneDiagnostics => _lastSceneDiagnostics;
    internal string PreparedCacheStatusNote => _preparedCacheStatusNote;
    internal uint CurrentDisplayMode => _nexoraSession?.DisplayMode ?? Settings.Viewer.DisplayMode;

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

        _globe = new GlobeScene(settings.Viewer, texturePackUri, deferHiResTexture: texturePackUri is null);
        if (settings.Viewer.InitialDisplayScale is { } initScale)
            _globe.FocusOnScale(settings.Viewer.Longitude, settings.Viewer.Latitude, initScale, 1200.0, 760.0, 0.0);
        InitializeComponent();
        UpdateDisplayModeMenuChecks(settings.Viewer.DisplayMode);
        PopulateStarfield(1220, 740);
        StateChanged += (_, _) =>
        {
            UpdateWindowChromeState();
            if (!_isClosing && WindowState != WindowState.Minimized && _currentScene is not null)
                _ = Dispatcher.InvokeAsync(ScheduleExchangeReloadIfActive, DispatcherPriority.Loaded);
        };
        GlobeSurface.SizeChanged += (_, e) =>
        {
            if (!_isClosing && GlobeSurface.ActualWidth > 1 && GlobeSurface.ActualHeight > 1)
            {
                UpdateCameraStatus();
                if (Math.Abs(e.NewSize.Width - _lastStarfieldSize.Width) >= 24.0 ||
                    Math.Abs(e.NewSize.Height - _lastStarfieldSize.Height) >= 24.0)
                {
                    PopulateStarfield(e.NewSize.Width, e.NewSize.Height);
                }

                bool significantSurfaceChange = _lastGlobeSurfaceSize.Width > 1 &&
                    (Math.Abs(e.NewSize.Width - _lastGlobeSurfaceSize.Width) >= 24.0 ||
                     Math.Abs(e.NewSize.Height - _lastGlobeSurfaceSize.Height) >= 24.0);
                _lastGlobeSurfaceSize = e.NewSize;
                if (_currentScene is not null && significantSurfaceChange)
                    ScheduleExchangeReloadIfActive();
            }
        };

        _exchangeReloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _exchangeReloadTimer.Tick += async (_, _) =>
        {
            _exchangeReloadTimer.Stop();
            if (!_isClosing && _loadMode == S101LoadMode.ExchangeSet)
                await RefreshExchangeSceneForCurrentViewAsync(GlobeSurface.ActualWidth, GlobeSurface.ActualHeight);
        };

        GlobeViewport.Camera = _globe.Camera;
        GlobeViewport.Children.Add(_globe.Visual);
        GlobeViewport.Children.Add(_globe.ChartVisual);
        GlobeViewport.Children.Add(_globe.EncVisual);
        GlobeViewport.Children.Add(_globe.SelectionVisual);
        UpdateCameraStatus();
        UpdateModeUi(settingsError);
        UpdateDiagnosticsTextureSummary();

        if (File.Exists(App.BundledNexoraPath))
            InitializeSdkSession(App.BundledNexoraPath);

        Loaded += async (_, _) =>
        {
            Task<bool> hiResTask = _globe.UpgradeToHighResTextureAsync();

            if (autoLoadChart && (_activeS101.Protected ||
                (_loadMode == S101LoadMode.SingleCell && _activeS101.SingleChart is not null) ||
                (_loadMode == S101LoadMode.ExchangeSet && _activeS101.BaseSource is not null)))
            {
                if (Settings.Viewer.InitialDisplayScale is { } loadedScale &&
                    GlobeSurface.ActualWidth > 1 && GlobeSurface.ActualHeight > 1)
                {
                    _globe.FocusOnScale(
                        Settings.Viewer.Longitude,
                        Settings.Viewer.Latitude,
                        loadedScale,
                        GlobeSurface.ActualWidth,
                        GlobeSurface.ActualHeight,
                        0.0);
                    UpdateCameraStatus();
                }

                if (_loadMode == S101LoadMode.ExchangeSet)
                    await RefreshExchangeSceneForCurrentViewAsync(GlobeSurface.ActualWidth, GlobeSurface.ActualHeight, forceReload: true);
                else
                    await LoadChartAsync(_activeS101, focusAfterLoad: true);
            }

            if (!_isClosing && await hiResTask && !_isClosing)
                UpdateDiagnosticsTextureSummary();
        };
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

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseAllOverlays();
            ClearInspectionSelection();
        }
    }

    private void OpenChartMenu(object sender, RoutedEventArgs e) => OpenButtonContextMenu(ChartMenuButton, ChartContextMenu);
    private void OpenViewMenu(object sender, RoutedEventArgs e) => OpenButtonContextMenu(ViewMenuButton, ViewContextMenu);

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleMaximizeWindow(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void UpdateWindowChromeState()
    {
        if (WindowState == WindowState.Maximized)
        {
            RootWindowBorder.Padding = new Thickness(7);
            RootWindowBorder.BorderThickness = new Thickness(0);
            MaximizeButton.Content = "❐";
            MaximizeButton.ToolTip = "이전 크기로 복원";
        }
        else
        {
            RootWindowBorder.Padding = new Thickness(0);
            RootWindowBorder.BorderThickness = new Thickness(1);
            MaximizeButton.Content = "□";
            MaximizeButton.ToolTip = "최대화";
        }
    }

    private void PopulateStarfield(double width, double height)
    {
        if (width < 10 || height < 10)
            return;
        _lastStarfieldSize = new Size(width, height);
        StarfieldCanvas.Children.Clear();

        var rng = new Random(20261211);
        int starCount = (int)Math.Clamp((width * height) / 4200.0, 140, 320);
        for (int i = 0; i < starCount; i++)
        {
            double x = rng.NextDouble() * width;
            double y = rng.NextDouble() * height;
            double roll = rng.NextDouble();
            double size = roll < 0.72 ? 1.1 : roll < 0.94 ? 1.8 : 2.5;
            byte alpha = (byte)rng.Next(65, roll > 0.92 ? 235 : 175);
            Color color = roll switch
            {
                < 0.25 => Color.FromArgb(alpha, 186, 218, 255),
                < 0.40 => Color.FromArgb(alpha, 255, 241, 214),
                _ => Color.FromArgb(alpha, 240, 247, 255),
            };
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var star = new System.Windows.Shapes.Ellipse { Width = size, Height = size, Fill = brush };
            Canvas.SetLeft(star, x);
            Canvas.SetTop(star, y);
            StarfieldCanvas.Children.Add(star);
        }
    }

    private static void OpenButtonContextMenu(FrameworkElement anchor, System.Windows.Controls.ContextMenu menu)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void CloseAllOverlays()
    {
        TiltPanel.Visibility = Visibility.Collapsed;
        DataSourcePanel.Visibility = Visibility.Collapsed;
        InfoOverlayPanel.Visibility = Visibility.Collapsed;
    }

    private void CloseOverlayPanels(object sender, RoutedEventArgs e) => CloseAllOverlays();

    private void OpenTiltPanel(object sender, RoutedEventArgs e)
    {
        bool wasVisible = TiltPanel.Visibility == Visibility.Visible;
        CloseAllOverlays();
        TiltPanel.Visibility = wasVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenDataSettingsPanel(object sender, RoutedEventArgs e)
    {
        bool wasVisible = DataSourcePanel.Visibility == Visibility.Visible;
        CloseAllOverlays();
        DataSourcePanel.Visibility = wasVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenHelpPanel(object sender, RoutedEventArgs e)
    {
        CloseAllOverlays();
        InfoOverlayTitle.Text = "조작 도움말";
        InfoOverlayBody.Text =
            "• 좌클릭 드래그: 지구본 회전\n" +
            "• 우클릭 드래그 / Shift+좌드래그 / 보기→기울기 조절: 시점 기울이기(0°~65°)\n" +
            "• 마우스 휠 / 우측 하단 + · −: 확대·축소\n" +
            "• 지도 클릭: 부표 정보 및 반경 10 km 내 관측 측심점 조회\n" +
            "• 우측 하단 나침반 클릭 / Esc: 정면 복귀 · 창 닫기";
        InfoOverlayPanel.Visibility = Visibility.Visible;
    }

    private void CloseInspectionCard(object sender, RoutedEventArgs e) => ClearInspectionSelection();

    private void ClearInspectionSelection()
    {
        _selectedBuoy = null;
        _lastSounding = null;
        _lastInspectionSummary = "";
        InspectionCard.Visibility = Visibility.Collapsed;
        UpdateHighlightVisual();
    }

    private void ToggleChartLayer(object sender, RoutedEventArgs e)
    {
        _chartLayerVisible = ToggleChartLayerMenuItem.IsChecked;
        _globe.ChartVisual.Content = _chartLayerVisible ? _currentCurvedChartModel : null;
        if (!_chartLayerVisible)
            _globe.EncVisual.Content = null;
    }

    private void UpdateModeUi(string? settingsError = null)
    {
        ModeToggleButton.Content = _loadMode == S101LoadMode.ExchangeSet ? "단일 셀 모드로 전환" : "다중 셀(Exchange)로 전환";
        ModeToggleButton.IsEnabled = _activeS101.BaseSource is not null && _activeS101.SingleChart is not null;

        if (settingsError is not null)
        {
            SettingsStatus.Text = $"설정 읽기 실패 · {settingsError} · 기본 카메라 적용";
        }
        else if (_activeS101.Protected)
        {
            SettingsStatus.Text = "보호 다중 셀(Exchange Set) · Trust Root + OEM 검증 활성";
        }
        else if (_loadMode == S101LoadMode.ExchangeSet)
        {
            string baseName = _activeS101.BaseSource is not null ? Path.GetFileName(_activeS101.BaseSource) : "미지정";
            string updName = _activeS101.UpdateSource is not null ? $" + Update({Path.GetFileName(_activeS101.UpdateSource)})" : "";
            SettingsStatus.Text = $"비보호 다중 셀 · Base: {baseName}{updName}";
        }
        else if (_activeS101.SingleChart is not null)
        {
            SettingsStatus.Text = $"비보호 단일 셀 · {Path.GetFileName(_activeS101.SingleChart)}";
        }
        else
        {
            SettingsStatus.Text = "실행 파일 옆 S100Viewer-Global.settings";
        }
    }

    private void UpdateDiagnosticsTextureSummary()
    {
    }

    private void UpdateDisplayModeMenuChecks(uint mode)
    {
        DisplayModeBaseItem.IsChecked = mode == 0;
        DisplayModeStandardItem.IsChecked = mode == 1;
        DisplayModeOtherItem.IsChecked = mode == 2;
    }

    private async void SetDisplayModeBase(object sender, RoutedEventArgs e) => await SetDisplayModeAsync(0);
    private async void SetDisplayModeStandard(object sender, RoutedEventArgs e) => await SetDisplayModeAsync(1);
    private async void SetDisplayModeOther(object sender, RoutedEventArgs e) => await SetDisplayModeAsync(2);

    internal async Task SetDisplayModeAsync(uint mode)
    {
        uint previousMode = CurrentDisplayMode;
        if (_nexoraSession is null)
        {
            UpdateDisplayModeMenuChecks(previousMode);
            return;
        }

        try
        {
            _exchangeReloadTimer.Stop();
            await _nexoraSession.SetDisplayModeAsync(mode);
            if (_loadMode == S101LoadMode.ExchangeSet && _currentScene is not null)
            {
                double vw = GlobeSurface.ActualWidth > 1 ? GlobeSurface.ActualWidth : 1200.0;
                double vh = GlobeSurface.ActualHeight > 1 ? GlobeSurface.ActualHeight : 760.0;
                if (!_globe.TryComputeVisibleBounds(vw, vh, out VisibleSurfaceBounds visible))
                {
                    UpdateDisplayModeMenuChecks(mode);
                    return;
                }

                _exchangeCts?.Cancel();
                _exchangeCts?.Dispose();
                _exchangeCts = new CancellationTokenSource();
                CancellationToken ct = _exchangeCts.Token;

                bool ok = await ExecuteRasterPatchOnlyAsync(_currentScene, visible, vw, vh, ct);
                if (!ok)
                {
                    await _nexoraSession.SetDisplayModeAsync(previousMode);
                    UpdateDisplayModeMenuChecks(previousMode);
                    return;
                }
            }

            UpdateDisplayModeMenuChecks(mode);
        }
        catch (Exception ex)
        {
            _lastLoadTelemetrySummary = $"SetDisplayModeError({mode}): {ex.GetType().Name}: {ex.Message}";
            try { await _nexoraSession.SetDisplayModeAsync(previousMode); } catch { }
            UpdateDisplayModeMenuChecks(previousMode);
        }
    }

    private void SetChartLoadingIndicator(bool isLoading)
    {
        ChartLoadingProgressBar.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetChartStatus(string shortBottomText, string detailedSdkText, bool isWarning = false)
    {
        BottomChartStatus.Text = shortBottomText;
        BottomChartStatus.Foreground = isWarning
            ? new SolidColorBrush(Color.FromRgb(180, 83, 9))
            : new SolidColorBrush(Color.FromRgb(43, 84, 130));
        _currentSdkStatusText = detailedSdkText;
    }

    private async void ToggleS101Mode(object sender, RoutedEventArgs e)
    {
        if (_loadMode == S101LoadMode.SingleCell && _activeS101.BaseSource is null)
        {
            SetChartStatus("경로 오류: S101_data_root 미지정", "경로 오류 · S101_data_root가 설정되지 않았습니다.", isWarning: true);
            return;
        }
        if (_loadMode == S101LoadMode.ExchangeSet && _activeS101.SingleChart is null)
        {
            SetChartStatus("경로 오류: S101_chart 미지정", "경로 오류 · S101_chart가 설정되지 않았습니다.", isWarning: true);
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

    private void ResetTilt(object sender, RoutedEventArgs e)
    {
        _globe.SetTilt(0.0);
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        _globe.Zoom(120);
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        _globe.Zoom(-120);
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

        _globe.FocusOn(bounds.CenterLongitudeDegrees, bounds.CenterLatitudeDegrees, 1.06);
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
        double vw = GlobeSurface.ActualWidth > 1 ? GlobeSurface.ActualWidth : 1200;
        double vh = GlobeSurface.ActualHeight > 1 ? GlobeSurface.ActualHeight : 760;
        _globe.ZoomAt(e.Delta, e.GetPosition(GlobeSurface), vw, vh);
        UpdateCameraStatus();
        ScheduleExchangeReloadIfActive();
        e.Handled = true;
    }

    internal void UpdateCameraStatus()
    {
        string region = DescribeSeaArea(_globe.Longitude, _globe.Latitude);
        string lonDir = _globe.Longitude >= 0 ? "E" : "W";
        string latDir = _globe.Latitude >= 0 ? "N" : "S";

        double vw = GlobeSurface.ActualWidth > 1 ? GlobeSurface.ActualWidth : 1200;
        double vh = GlobeSurface.ActualHeight > 1 ? GlobeSurface.ActualHeight : 760;
        var (metersPerDip, scaleDenom) = _globe.ComputeCenterGroundScale(vw, vh);
        string scaleLabel = scaleDenom switch
        {
            < 10_000 => $"1:{Math.Max(100, Math.Round(scaleDenom / 100) * 100):N0}",
            < 1_000_000 => $"1:{Math.Round(scaleDenom / 1000) * 1000:N0}",
            _ => $"1:{Math.Round(scaleDenom / 10000) * 10000:N0}"
        };

        CameraStatus.Text =
            $"{region} · {Math.Abs(_globe.Latitude):F4}°{latDir} {Math.Abs(_globe.Longitude):F4}°{lonDir} · {scaleLabel} (~{metersPerDip:F1}m/px) · 기울기 {_globe.TiltDegrees:F0}°";

        _updatingTiltUi = true;
        TiltSlider.Value = _globe.TiltDegrees;
        TiltValueText.Text = $"{_globe.TiltDegrees:F0}°";
        CompassTiltText.Text = $" {_globe.TiltDegrees:F0}°";
        _updatingTiltUi = false;
    }

    private static string DescribeSeaArea(double lon, double lat)
    {
        if (lon is >= 128.5 and <= 129.6 && lat is >= 34.8 and <= 35.4)
            return "부산항";
        if (lon is >= 126.1 and <= 127.0 && lat is >= 37.1 and <= 37.8)
            return "인천항";
        if (lon is >= 124.0 and <= 132.0 && lat is >= 32.0 and <= 39.0)
            return "한반도 해역";
        if (lon is >= -81.0 and <= -73.0 && lat is >= 32.0 and <= 42.0)
            return "미 동부 해역";
        return "지구본";
    }

    internal async Task InspectAtViewportDipAsync(Point viewportDip, double viewportWidth, double viewportHeight)
    {
        long gen = _sceneGeneration;
        long reqId = ++_soundingRequestId;

        if (!_globe.TryPickSurfaceGeo(viewportDip, viewportWidth, viewportHeight, out double clickLon, out double clickLat))
        {
            ClearInspectionSelection();
            _lastInspectionSummary = "우주/빈 영역 클릭 · 지표 교차 없음 (선택 해제)";
            return;
        }

        if (_isLoadingChart)
        {
            CardBuoyText.Text = $"클릭 위치 ({clickLon:F5}°, {clickLat:F5}°)";
            CardSoundingText.Text = "새 해도 장면 준비 중입니다. 완료 후 다시 클릭하세요.";
            InspectionCard.Visibility = Visibility.Visible;
            _lastInspectionSummary = CardSoundingText.Text;
            return;
        }

        BuoyPickTarget? pickedBuoy = FindNearestVisibleBuoy(viewportDip, viewportWidth, viewportHeight);
        if (pickedBuoy is null && _currentScene is not null && _nexoraSession is not null)
        {
            try
            {
                NxGeoBounds clickBox = NxGeoBounds.Create(
                    Math.Max(-180.0, clickLon - 0.02),
                    Math.Max(-89.9, clickLat - 0.02),
                    Math.Min(180.0, clickLon + 0.02),
                    Math.Min(89.9, clickLat + 0.02));
                string localJson = await _nexoraSession.QueryLoadedChartObjectsAsync(clickBox);
                if (!_isClosing && gen == _sceneGeneration && reqId == _soundingRequestId)
                {
                    S101ChartScene localScene = await Task.Run(() => S101ChartQueryParser.Parse(localJson));
                    IReadOnlyList<BuoyPickTarget> localTargets = EncLayerBuilder.BuildBuoyTargets(localScene);
                    if (localTargets.Count > 0)
                    {
                        IReadOnlyList<BuoyPickTarget> prev = _buoyTargets;
                        _buoyTargets = localTargets;
                        pickedBuoy = FindNearestVisibleBuoy(viewportDip, viewportWidth, viewportHeight);
                        if (pickedBuoy is null)
                            _buoyTargets = prev;
                    }
                }
            }
            catch
            {
                // 클릭 주변 부표 보강 실패 시 기존 결과 유지
            }
        }
        _selectedBuoy = pickedBuoy;
        _lastSounding = null;
        UpdateHighlightVisual();

        string buoySummary = pickedBuoy is not null
            ? FormatBuoySummary(pickedBuoy)
            : "부표 미선택";

        if (_currentScene is null || _nexoraSession is null)
        {
            CardBuoyText.Text = $"{buoySummary} · ({clickLon:F5}°, {clickLat:F5}°)";
            CardSoundingText.Text = "열린 해도가 없습니다.";
            InspectionCard.Visibility = Visibility.Visible;
            _lastInspectionSummary = $"{buoySummary} · 클릭 위치 ({clickLon:F5}°, {clickLat:F5}°) · 열린 해도 없음";
            return;
        }

        CardBuoyText.Text = buoySummary;
        CardSoundingText.Text = $"클릭 ({clickLon:F5}°, {clickLat:F5}°) · 반경 {DefaultSoundingSearchRadiusMeters / 1000.0:F0} km 내 측심점 조회 중...";
        InspectionCard.Visibility = Visibility.Visible;
        _lastInspectionSummary = $"{buoySummary} · 측심점 조회 중...";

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
                CardSoundingText.Text =
                    $"클릭 ({clickLon:F5}°, {clickLat:F5}°) · 반경 {DefaultSoundingSearchRadiusMeters / 1000.0:F0} km 내 측심점 없음";
                _lastInspectionSummary = $"{buoySummary} · {CardSoundingText.Text}";
            }
            else
            {
                CardSoundingText.Text =
                    $"관측 측심점(보간·통항 판정 아님): 수심 {sounding.DepthMeters:F1}m · " +
                    $"좌표 ({sounding.LongitudeDegrees:F5}°, {sounding.LatitudeDegrees:F5}°) · " +
                    $"거리 {sounding.DistanceMeters:F1}m · 출처 {sounding.DatasetId}";
                _lastInspectionSummary = $"{buoySummary} | {CardSoundingText.Text}";
            }
        }
        catch (Exception error) when (error is NexoraException or InvalidOperationException or ObjectDisposedException)
        {
            if (_isClosing || gen != _sceneGeneration || reqId != _soundingRequestId)
                return;
            CardSoundingText.Text = $"측심점 조회 오류: {error.Message}";
            _lastInspectionSummary = $"{buoySummary} · {CardSoundingText.Text}";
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
            _globe.SetSelectionContent(null, default);
            return;
        }

        GeoPoint? buoyPt = _selectedBuoy?.Position;
        GeoPoint? sndPt = _lastSounding is { } s
            ? new GeoPoint(s.LongitudeDegrees, s.LatitudeDegrees)
            : null;
        Vector3D origin = _globe.CurrentOriginOffset;
        _globe.SetSelectionContent(
            EncLayerBuilder.BuildHighlightModel(buoyPt, sndPt, origin, _globe.HeightAboveSurface),
            origin);
    }

    private static string FormatBuoySummary(BuoyPickTarget target)
    {
        S101ChartObject obj = target.ChartObject;
        string name = string.IsNullOrWhiteSpace(obj.FeatureName) ? "(이름 없음)" : obj.FeatureName;
        return $"부표: {name} [{obj.FeatureCode}] · {obj.DatasetId} #{obj.SourceFeatureId} [p{target.PartIndex}:{target.PointIndex}] " +
               $"({target.Position.LongitudeDegrees:F6}°, {target.Position.LatitudeDegrees:F6}°)";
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

            // Context 생성 직후 첫 로드 전에 준비 캐시와 표시 모드를 적용한다.
            try
            {
                var cacheCfg = new PreparedCacheConfig(
                    Settings.Viewer.PreparedCacheEnabled,
                    Settings.Viewer.PreparedCacheMaxMiB,
                    Settings.Viewer.EffectivePreparedCacheDirectory);
                session.ConfigurePreparedCacheAsync(cacheCfg).GetAwaiter().GetResult();
                _preparedCacheStatusNote = cacheCfg.Enabled
                    ? $"활성 ({cacheCfg.MaximumMebibytes} MiB, {cacheCfg.DirectoryPath})"
                    : "비활성";
            }
            catch (Exception cacheEx)
            {
                _preparedCacheStatusNote = $"비활성 폴백 ({cacheEx.Message})";
            }

            try
            {
                session.SetDisplayModeAsync(Settings.Viewer.DisplayMode).GetAwaiter().GetResult();
            }
            catch
            {
                // 표시 모드 설정 실패 시 SDK 기본값 유지
            }

            bool hasQueryCap = session.Capabilities.HasFlag(NexoraCapabilities.S101ChartQuery);
            SetChartStatus(
                hasQueryCap ? "해도 대기 중" : "S101_CHART_QUERY 미지원",
                hasQueryCap
                    ? $"NEXORA {session.SdkVersion} · ABI {session.AbiVersion} 준비 완료 · 해도 미열림"
                    : $"NEXORA {session.SdkVersion} · ABI {session.AbiVersion} · S101_CHART_QUERY 미지원",
                isWarning: !hasQueryCap);
        }
        catch (Exception error) when (error is ArgumentException or DllNotFoundException or
            BadImageFormatException or EntryPointNotFoundException or InvalidOperationException or NexoraException)
        {
            _nexoraSession?.Dispose();
            _nexoraSession = null;
            SetChartStatus("NEXORA 로드 실패", $"NEXORA 로드 실패 · {error.Message}", isWarning: true);
        }
    }

    private static bool BoundsContains(NxGeoBounds outer, VisibleSurfaceBounds inner) =>
        !inner.CrossesAntimeridian &&
        inner.WestLongitudeDegrees >= outer.WestLongitudeDegrees - 1e-5 &&
        inner.EastLongitudeDegrees <= outer.EastLongitudeDegrees + 1e-5 &&
        inner.SouthLatitudeDegrees >= outer.SouthLatitudeDegrees - 1e-5 &&
        inner.NorthLatitudeDegrees <= outer.NorthLatitudeDegrees + 1e-5;

    private static bool BoundsContains(NxGeoBounds outer, NxGeoBounds inner) =>
        inner.WestLongitudeDegrees >= outer.WestLongitudeDegrees - 1e-5 &&
        inner.EastLongitudeDegrees <= outer.EastLongitudeDegrees + 1e-5 &&
        inner.SouthLatitudeDegrees >= outer.SouthLatitudeDegrees - 1e-5 &&
        inner.NorthLatitudeDegrees <= outer.NorthLatitudeDegrees + 1e-5;

    internal async Task<bool> RefreshExchangeSceneForCurrentViewAsync(
        double viewportWidth,
        double viewportHeight,
        bool forceReload = false,
        S101Settings? overrideSettings = null,
        bool renderPortrayalPatch = true)
    {
        S101Settings s101 = overrideSettings ?? _activeS101;
        if (_isClosing)
            return false;

        _exchangeReloadTimer.Stop();

        if (!_globe.TryComputeVisibleBounds(viewportWidth, viewportHeight, out VisibleSurfaceBounds visible))
            return false;

        if (visible.IsGlobalOverview)
        {
            _exchangeCts?.Cancel();
            ClearVisualSceneOnly();
            _lastLoadedSelectionBounds = null;
            _lastRenderedEffectiveBounds = null;
            SetChartStatus(
                "광역 개요 · 확대 시 해도 표시",
                "다중 셀 대기(광역 개요) · 확대하면 해당 해역 셀을 자동 로드합니다");
            return false;
        }

        bool selectionCovers = _currentScene is not null &&
            _lastLoadedSelectionBounds is { } loadedBounds &&
            loadedBounds.Contains(visible) &&
            Math.Abs(_lastLoadedScaleBand - visible.ScaleBand) <= 1 &&
            (!(_lastSceneDiagnostics?.CellLimitApplied ?? false) ||
             (_lastLoadedVisibleBounds is { } loadedVis && loadedVis.Expand(0.06).Contains(visible)));

        if (!forceReload && selectionCovers)
        {
            if (!renderPortrayalPatch)
                return true;

            var (expectedW, expectedH, _, _) = ComputePatchRenderSpec(viewportWidth, viewportHeight, includeTargetScale: false, visible: visible);
            bool resolutionMatches = Math.Abs(_lastRenderedPatchSize.Width - expectedW) <= 16 &&
                                     Math.Abs(_lastRenderedPatchSize.Height - expectedH) <= 16;
            if (_lastRenderedEffectiveBounds is { } eff &&
                BoundsContains(eff, visible) &&
                _lastRenderedScaleBand == visible.ScaleBand &&
                resolutionMatches)
            {
                return true;
            }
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

        if (!forceReload && selectionCovers && renderPortrayalPatch && _currentScene is not null)
        {
            return await ExecuteRasterPatchOnlyAsync(_currentScene, visible, viewportWidth, viewportHeight, ct);
        }

        return await ExecuteExchangeLoadAsync(s101, visible, renderPortrayalPatch, viewportWidth, viewportHeight, ct);
    }

    private (double DpiX, double DpiY) GetCurrentDpiScale()
    {
        try
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            return (Math.Max(1.0, dpi.DpiScaleX), Math.Max(1.0, dpi.DpiScaleY));
        }
        catch
        {
            return (1.0, 1.0);
        }
    }

    private (int RenderWidth, int RenderHeight, GeoPoint? CenterGeo, double? TargetDisplayScale) ComputePatchRenderSpec(
        double viewportWidth,
        double viewportHeight,
        bool includeTargetScale,
        VisibleSurfaceBounds? visible = null)
    {
        const int MaxRenderDimension = 3072;
        const double PixelSizeMeters = 0.0002645833333333333;
        double w = viewportWidth > 1 ? viewportWidth : 1200;
        double h = viewportHeight > 1 ? viewportHeight : 760;
        var (dpiX, dpiY) = GetCurrentDpiScale();
        // 물리 장치 픽셀 기준 1:1 texel-to-pixel + 사방 12% 오버스캔(1.24x) 확보.
        // 초대형/울트라와이드 모니터에서 상한(3072px)에 걸릴 경우 비율을 유지해 축소하고 targetScale을 역보정해 전체 화면을 덮는다.
        double desiredW = w * 1.24 * dpiX;
        double desiredH = h * 1.24 * dpiY;
        double fitScale = Math.Min(1.0, Math.Min((double)MaxRenderDimension / desiredW, (double)MaxRenderDimension / desiredH));
        int rw = Math.Clamp((int)Math.Round(desiredW * fitScale), 256, MaxRenderDimension);
        int rh = Math.Clamp((int)Math.Round(desiredH * fitScale), 256, MaxRenderDimension);

        GeoPoint? centerGeo = null;
        double? targetScale = null;
        if (includeTargetScale)
        {
            var (mppX, scaleX, _, _) = _globe.ComputeCenterHorizontalAndVerticalScale(viewportWidth, viewportHeight);
            if (_globe.TiltDegrees < 5.0)
            {
                if (scaleX > 0)
                {
                    double texelsPerDip = rw / (w * 1.24);
                    centerGeo = new GeoPoint(_globe.Longitude, _globe.Latitude);
                    targetScale = scaleX / Math.Max(0.1, texelsPerDip);
                }
            }
            else if (visible is { } vis && mppX > 0 && scaleX > 0)
            {
                // 기울기 적용 시 사다리꼴 상단 지평선 영역까지 포함하되 중심 축척이 급격히 축소(1:2,000,000+)되지 않도록
                // 패치 중심을 가시 영역 중앙으로 두고 MaxRenderDimension(3072px)까지 해상도를 확장해 축척을 유지한다.
                VisibleSurfaceBounds renderTarget = vis.Expand(0.12);
                double midLon = 0.5 * (renderTarget.WestLongitudeDegrees + renderTarget.EastLongitudeDegrees);
                double midLat = 0.5 * (renderTarget.SouthLatitudeDegrees + renderTarget.NorthLatitudeDegrees);
                double cosLat = Math.Max(0.15, Math.Cos(midLat * Math.PI / 180.0));
                double spanLonMeters = Math.Max(1.0, (renderTarget.EastLongitudeDegrees - renderTarget.WestLongitudeDegrees) * 111_320.0 * cosLat);
                double spanLatMeters = Math.Max(1.0, (renderTarget.NorthLatitudeDegrees - renderTarget.SouthLatitudeDegrees) * 110_574.0);

                double texelMeters = Math.Max(0.01, mppX / dpiX);
                double tiltedDesiredW = Math.Max(desiredW, spanLonMeters / texelMeters);
                double tiltedDesiredH = Math.Max(desiredH, spanLatMeters / texelMeters);
                double fitTilt = Math.Min(1.0, Math.Min((double)MaxRenderDimension / tiltedDesiredW, (double)MaxRenderDimension / tiltedDesiredH));
                rw = Math.Clamp((int)Math.Round(tiltedDesiredW * fitTilt), 256, MaxRenderDimension);
                rh = Math.Clamp((int)Math.Round(tiltedDesiredH * fitTilt), 256, MaxRenderDimension);

                double requiredScale = Math.Max(spanLonMeters / rw, spanLatMeters / rh) / PixelSizeMeters;
                centerGeo = new GeoPoint(midLon, midLat);
                targetScale = Math.Max(scaleX / dpiX, requiredScale);
            }
        }
        return (rw, rh, centerGeo, targetScale);
    }

    private async Task<bool> ExecuteRasterPatchOnlyAsync(
        S101ChartScene scene,
        VisibleSurfaceBounds visible,
        double viewportWidth,
        double viewportHeight,
        CancellationToken ct)
    {
        if (_nexoraSession is null)
            return false;

        _isLoadingChart = true;
        SetChartLoadingIndicator(true);
        long gen = _sceneGeneration;
        try
        {
            VisibleSurfaceBounds renderTarget = visible.Expand(0.12);
            NxGeoBounds renderBounds = NxGeoBounds.Create(
                renderTarget.WestLongitudeDegrees,
                renderTarget.SouthLatitudeDegrees,
                renderTarget.EastLongitudeDegrees,
                renderTarget.NorthLatitudeDegrees);
            var (renderW, renderH, centerGeo, targetScale) = ComputePatchRenderSpec(
                viewportWidth, viewportHeight, includeTargetScale: true, visible: visible);

            RenderPatchData patch = await _nexoraSession.RenderChartPatchAsync(
                renderBounds, renderW, renderH, ct, centerGeo, targetScale);
            if (_isClosing || ct.IsCancellationRequested || gen != _sceneGeneration)
            {
                _lastLoadTelemetrySummary = $"RasterPatchAbortedBeforeBuild(closing={_isClosing}, cancel={ct.IsCancellationRequested}, gen={gen}, sceneGen={_sceneGeneration})";
                return false;
            }

            Vector3D buildOrigin = _globe.CurrentOriginOffset;
            double heightAbove = _globe.HeightAboveSurface;
            CurvedChartBuildResult curved = await Task.Run(() => CurvedChartBuilder.Build(patch, scene, buildOrigin, heightAbove), ct);
            if (_isClosing || ct.IsCancellationRequested || gen != _sceneGeneration)
            {
                _lastLoadTelemetrySummary = $"RasterPatchAbortedAfterBuild(closing={_isClosing}, cancel={ct.IsCancellationRequested}, gen={gen}, sceneGen={_sceneGeneration})";
                return false;
            }

            _currentCurvedChartModel = curved.Model;
            _lastPlanarBitmap = curved.PlanarBitmap;
            _lastRenderPatch = patch;
            _lastRenderedEffectiveBounds = patch.EffectiveBounds;
            _lastRenderedScaleBand = visible.ScaleBand;
            _lastRenderedPatchSize = (patch.Width, patch.Height);
            _globe.SetChartContent(_chartLayerVisible ? curved.Model : null, buildOrigin);
            UpdateDiagnosticsTextureSummary();
            return true;
        }
        catch (OperationCanceledException)
        {
            _lastLoadTelemetrySummary = $"ExchangeCancelled(gen={gen}, sceneGen={_sceneGeneration})";
            return false;
        }
        finally
        {
            _isLoadingChart = false;
            SetChartLoadingIndicator(false);
            if (_pendingExchangeReload && !_isClosing && _loadMode == S101LoadMode.ExchangeSet)
            {
                _pendingExchangeReload = false;
                _ = Dispatcher.InvokeAsync(async () =>
                    await RefreshExchangeSceneForCurrentViewAsync(GlobeSurface.ActualWidth, GlobeSurface.ActualHeight));
            }
        }
    }

    private async Task<bool> ExecuteExchangeLoadAsync(
        S101Settings s101,
        VisibleSurfaceBounds visible,
        bool renderPortrayalPatch,
        double viewportWidth,
        double viewportHeight,
        CancellationToken ct)
    {
        _isLoadingChart = true;
        SetChartLoadingIndicator(true);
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
                    SetChartStatus("SDK 로드 실패", "SDK 로드 실패 · NEXORA.dll이 준비되지 않았습니다.", isWarning: true);
                    return false;
                }
            }

            ProtectedExchangeOptions? protectedOpts = null;
            if (s101.Protected)
            {
                string? authError = ValidateProtectedExchangePaths(s101, out protectedOpts);
                if (authError is not null || protectedOpts is null)
                {
                    _verifiedCoverageCache.Clear();
                    ClearVisualSceneOnly();
                    SetChartStatus("⚠ 보호 인증 오류 (클릭해 확인)", $"보호 인증 오류 · {authError}", isWarning: true);
                    return false;
                }
            }

            string? pathError = ValidateExchangePaths(s101, out string? baseCatPath, out string? updCatPath);
            if (pathError is not null || baseCatPath is null)
            {
                string preserved = _currentScene is not null ? "이전 유효 장면 유지" : "표시 없음";
                SetChartStatus("⚠ 카탈로그 경로 오류", $"다중 셀 경로 오류 · {pathError} · ({preserved})", isWarning: true);
                return false;
            }

            double visibleLonSpan = visible.EastLongitudeDegrees - visible.WestLongitudeDegrees;
            bool isWideOverviewScale = visibleLonSpan >= 8.0;
            bool isHarborDetailScale = visibleLonSpan < 0.06;
            // 광역(lonSpan >= 8도)에서는 가시 영역 그대로 + 12셀 상한, 항내 초근접(lonSpan < 0.06도)에서는 레벨6(101KR006*) 포함을 위해 12셀 + 5% 여백,
            // 일반 연안(부산 1:175,000 등)은 8셀을 유지해 소축척 접안 셀 과다 로드를 방지한다.
            VisibleSurfaceBounds selectionBounds = isWideOverviewScale
                ? visible
                : isHarborDetailScale
                    ? visible.Expand(0.05)
                    : visible.Expand(0.15);
            // 셀 선택용 bounds는 근접 확대(1:100)에서도 최소 0.02도 폭을 보장해 nxSelectS101Cells의 극소 범위 오류를 방지한다.
            double minSelHalfSpan = 0.01;
            double selW = Math.Max(-180.0, Math.Min(selectionBounds.WestLongitudeDegrees, _globe.Longitude - minSelHalfSpan));
            double selE = Math.Min(180.0, Math.Max(selectionBounds.EastLongitudeDegrees, _globe.Longitude + minSelHalfSpan));
            double selS = Math.Max(-89.9, Math.Min(selectionBounds.SouthLatitudeDegrees, _globe.Latitude - minSelHalfSpan));
            double selN = Math.Min(89.9, Math.Max(selectionBounds.NorthLatitudeDegrees, _globe.Latitude + minSelHalfSpan));
            selectionBounds = selectionBounds with
            {
                WestLongitudeDegrees = selW,
                SouthLatitudeDegrees = selS,
                EastLongitudeDegrees = selE,
                NorthLatitudeDegrees = selN,
            };
            VisibleSurfaceBounds renderTarget = visible.Expand(0.12);
            NxGeoBounds selNx = NxGeoBounds.Create(selW, selS, selE, selN);
            NxGeoBounds renderNx = NxGeoBounds.Create(
                renderTarget.WestLongitudeDegrees,
                renderTarget.SouthLatitudeDegrees,
                renderTarget.EastLongitudeDegrees,
                renderTarget.NorthLatitudeDegrees);
            NxGeoBounds qryNx = renderPortrayalPatch
                ? NxGeoBounds.Create(
                    visible.WestLongitudeDegrees,
                    visible.SouthLatitudeDegrees,
                    visible.EastLongitudeDegrees,
                    visible.NorthLatitudeDegrees)
                : renderNx;

            string regionNote = visible.CrossesAntimeridian
                ? " [날짜변경선 클램프]"
                : visible.NearPole
                    ? " [극지 클램프]"
                    : "";

            SetChartStatus(
                "해도 준비 중…",
                $"다중 셀 로딩 중 ({visible.WestLongitudeDegrees:F2}°~{visible.EastLongitudeDegrees:F2}°, " +
                $"{visible.SouthLatitudeDegrees:F2}°~{visible.NorthLatitudeDegrees:F2}° · ~{visible.TargetGroundMetersPerPixel:F0}m/px)...");

            var (renderW, renderH, targetCenterGeo, targetDisplayScale) = ComputePatchRenderSpec(
                viewportWidth, viewportHeight, includeTargetScale: renderPortrayalPatch, visible: visible);

            uint maxCells = (isWideOverviewScale || isHarborDetailScale || _globe.TiltDegrees >= 15.0) ? 12u : DefaultExchangeMaxCells;
            var cachedKeys = _verifiedCoverageCache
                .Where(kv => BoundsContains(kv.Value.QueriedBounds, visible))
                .Select(kv => kv.Key)
                .ToHashSet();
            NexoraExchangeSceneResponse response = await _nexoraSession.LoadExchangeSceneAndQueryAsync(
                s101.FeatureCatalogue!,
                s101.PortrayalCatalogue!,
                baseCatPath,
                updCatPath,
                selNx,
                qryNx,
                maxCells,
                protectedOpts,
                renderPortrayalPatch,
                renderW,
                renderH,
                ct,
                renderNx,
                targetCenterGeo,
                targetDisplayScale,
                cachedKeys);

            if (_isClosing || ct.IsCancellationRequested || gen != _sceneGeneration)
                return false;

            if (!response.HasCells)
            {
                ClearVisualSceneOnly();
                _lastLoadedSelectionBounds = selectionBounds;
                _lastLoadedScaleBand = visible.ScaleBand;
                _lastRenderedEffectiveBounds = null;
                _lastSceneDiagnostics = null;
                SetChartStatus(
                    "해당 해역에 S-101 셀 없음",
                    $"다중 셀 · 해당 해역에 S-101 셀 없음 (지구본만 표시){regionNote}");
                return true;
            }

            S101SceneDiagnostics diag = S101SceneDiagnostics.Parse(response.RawSceneInfoJson);
            _lastSceneDiagnostics = diag;

            S101ParseStats? parseStats = null;
            S101ChartScene scene;
            bool reusedVerifiedCoverage = false;
            if (response.RawObjectsUtf8Pages is { Count: > 0 } utf8Pages)
            {
                scene = await Task.Run(() => S101ChartQueryParser.ParseCoverageAndBuoysFromUtf8(utf8Pages, out parseStats), ct);
                CacheVerifiedCoverage(diag, scene, qryNx);
            }
            else if (response.RawObjectsJsonPages is { Count: > 0 } jsonPages)
            {
                scene = await Task.Run(() => S101ChartQueryParser.ParseMergedWithStats(jsonPages, out parseStats), ct);
                CacheVerifiedCoverage(diag, scene, qryNx);
            }
            else if (diag.CommittedCells is { Count: > 0 } committed &&
                     committed.All(c => _verifiedCoverageCache.TryGetValue((c.DatasetId, c.Edition, c.Updates), out var entry) &&
                                        BoundsContains(entry.QueriedBounds, visible)))
            {
                reusedVerifiedCoverage = true;
                var cachedObjects = new List<S101ChartObject>();
                var cellSummaries = new List<S101CellSummary>();
                for (int i = 0; i < committed.Count; i++)
                {
                    S101CommittedCellInfo c = committed[i];
                    cellSummaries.Add(new S101CellSummary(i, c.DatasetId, c.OptimumDisplayScale));
                    cachedObjects.AddRange(_verifiedCoverageCache[(c.DatasetId, c.Edition, c.Updates)].Objects);
                }
                GeoBoundsSummary? bounds = response.RenderPatch is { } rp
                    ? new GeoBoundsSummary(rp.EffectiveBounds.WestLongitudeDegrees, rp.EffectiveBounds.SouthLatitudeDegrees,
                        rp.EffectiveBounds.EastLongitudeDegrees, rp.EffectiveBounds.NorthLatitudeDegrees)
                    : null;
                scene = new S101ChartScene(S101ChartQueryParser.ExpectedSchema, "cached-verified", 0, cellSummaries, cachedObjects, bounds);
                int covCount = cachedObjects.Count(o => string.Equals(o.FeatureCode, "DataCoverage", StringComparison.Ordinal));
                parseStats = new S101ParseStats(0, cachedObjects.Count, 0, covCount, 0);
            }
            else
            {
                ClearVisualSceneOnly();
                _lastLoadedSelectionBounds = selectionBounds;
                _lastLoadedScaleBand = visible.ScaleBand;
                _lastRenderedEffectiveBounds = null;
                SetChartStatus(
                    "해당 해역에 S-101 셀 없음",
                    $"다중 셀 · 해당 해역에 S-101 셀 없음 (지구본만 표시){regionNote}");
                return true;
            }

            Vector3D buildOrigin = _globe.CurrentOriginOffset;
            double heightAbove = _globe.HeightAboveSurface;
            CurvedChartBuildResult? curved = null;
            EncLayerBuildResult? vectorBuilt = null;
            IReadOnlyList<BuoyPickTarget> buoyTargets;
            int coastCount;
            int buoyCount;
            double buoyBuildMs = 0;

            if (response.RenderPatch is { } patch)
            {
                curved = await Task.Run(() => CurvedChartBuilder.Build(patch, scene, buildOrigin, heightAbove), ct);
                var swBuoy = System.Diagnostics.Stopwatch.StartNew();
                buoyTargets = await Task.Run(() => EncLayerBuilder.BuildBuoyTargets(scene), ct);
                swBuoy.Stop();
                buoyBuildMs = swBuoy.Elapsed.TotalMilliseconds;
                coastCount = scene.Coastlines.Count();
                buoyCount = scene.Buoys.Count();
            }
            else
            {
                vectorBuilt = await Task.Run(() => EncLayerBuilder.Build(scene, buildOrigin), ct);
                buoyTargets = vectorBuilt.BuoyTargets;
                coastCount = vectorBuilt.CoastlineCount;
                buoyCount = vectorBuilt.BuoyCount;
            }

            if (response.Telemetry is { } tel && parseStats is not null)
            {
                string cacheTag = diag.Cache is { } dc
                    ? $" diskHits={dc.DiskHits} diskMiss={dc.DiskMisses} memHits={dc.MemoryHits} luaMs={dc.PortrayalLuaMs:F0} lookupMs={dc.CacheLookupMs:F0} saveMs={dc.DiskSaveMs:F0}"
                    : "";
                _lastLoadTelemetrySummary =
                    $"selMs={tel.SelectCellsMs:F1} loadMs={tel.LoadSceneMs:F1} renderMs={tel.RenderPatchMs:F1} infoMs={tel.SceneInfoMs:F1} " +
                    $"queryMs={tel.QueryObjectsMs:F1} calls={tel.QueryCallCount} sceneLimits={tel.SceneLimitCount} maxDepth={tel.MaxSubdivisionDepth} " +
                    $"jsonBytes={tel.QueryJsonBytes} parseMs={parseStats.ParseMilliseconds:F1} rawObjs={parseStats.RawObjectCount} " +
                    $"dedupObjs={parseStats.DedupedObjectCount} dupObjs={parseStats.DuplicateObjectCount} covObjs={parseStats.DataCoverageCount} " +
                    $"covReuse={reusedVerifiedCoverage} curvedMs={(curved?.BuildMilliseconds ?? 0):F1} buoyBuildMs={buoyBuildMs:F1}{cacheTag}";
            }

            if (_isClosing || ct.IsCancellationRequested || gen != _sceneGeneration)
                return false;

            _currentScene = scene;
            _buoyTargets = buoyTargets;
            ClearInspectionSelection();
            _lastLoadedSelectionBounds = selectionBounds;
            _lastLoadedVisibleBounds = visible;
            _lastLoadedScaleBand = visible.ScaleBand;

            if (curved is not null)
            {
                _currentCurvedChartModel = curved.Model;
                _lastPlanarBitmap = curved.PlanarBitmap;
                _lastRenderPatch = response.RenderPatch;
                _lastRenderedEffectiveBounds = response.RenderPatch!.EffectiveBounds;
                _lastRenderedScaleBand = visible.ScaleBand;
                _lastRenderedPatchSize = (response.RenderPatch.Width, response.RenderPatch.Height);
                _globe.SetChartContent(_chartLayerVisible ? curved.Model : null, buildOrigin);
                _globe.SetEncContent(null, default);
            }
            else
            {
                _currentCurvedChartModel = null;
                _lastPlanarBitmap = null;
                _lastRenderPatch = null;
                _lastRenderedEffectiveBounds = null;
                _globe.SetChartContent(null, default);
                _globe.SetEncContent(_chartLayerVisible ? vectorBuilt!.Model : null, buildOrigin);
            }

            FocusChartMenuItem.IsEnabled = scene.Bounds is not null;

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
            string covNote = curved is not null ? $" · 커버리지 폴리곤 {curved.CoveragePolygonCount}개" : "";

            SetChartStatus(
                $"{modeLabel} {response.SelectedCells}셀 · 업데이트 {response.AppliedUpdates}건",
                $"NEXORA {response.SdkVersion} · {modeLabel}({response.SelectedCells}개, 후보 {response.CandidateCellCount}개, 업데이트 {response.AppliedUpdates}건{diagNote}{covNote}): " +
                $"{cellList} · 전체 {scene.Objects.Count}개 (해안선 {coastCount}, 부표 {buoyCount}){regionNote}");

            return true;
        }
        catch (OperationCanceledException)
        {
            _lastLoadTelemetrySummary = $"ExchangeCancelled(gen={gen}, sceneGen={_sceneGeneration})";
            return false;
        }
        catch (NexoraException error) when (error.ResultCode == NexoraResult.Authorization)
        {
            if (_isClosing || gen != _sceneGeneration)
                return false;
            ClearVisualSceneOnly();
            SetChartStatus("⚠ 보호 인증 오류 (클릭해 확인)", $"보호 인증 오류 [Authorization] · {error.Message}", isWarning: true);
            return false;
        }
        catch (NexoraException error) when (error.ResultCode == NexoraResult.SceneLimit)
        {
            if (_isClosing || gen != _sceneGeneration)
                return false;
            string preserved = _currentScene is not null ? "이전 유효 장면 유지" : "표시 없음";
            SetChartStatus("⚠ 조회 상한 도달 · 더 확대하세요", $"다중 셀 · 조회 상한 도달(65,536객체/64MiB 초과) · 더 확대하세요 ({preserved})", isWarning: true);
            return false;
        }
        catch (Exception error) when (error is NexoraException or InvalidDataException or InvalidOperationException or IOException or ArgumentException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            if (_isClosing || gen != _sceneGeneration)
                return false;
            if (s101.Protected)
            {
                ClearVisualSceneOnly();
                SetChartStatus("⚠ 보호 해도 오류 (클릭해 확인)", $"보호 다중 셀 오류 · {error.Message}", isWarning: true);
            }
            else
            {
                string preserved = _currentScene is not null ? "이전 유효 장면 유지" : "표시 없음";
                SetChartStatus("⚠ 해도 로드 오류 (클릭해 확인)", $"다중 셀 오류 · {error.Message} ({preserved})", isWarning: true);
            }
            return false;
        }
        finally
        {
            _isLoadingChart = false;
            SetChartLoadingIndicator(false);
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
        SetChartLoadingIndicator(true);
        _sceneGeneration++;
        _soundingRequestId++;
        try
        {
            if (s101.Protected)
            {
                await ClearEncSceneAsync();
                SetChartStatus("⚠ 보호 단일 셀 미지원", "보호 S-101 단일 셀은 미지원 · Exchange Set(S101_data_root)을 사용하세요.", isWarning: true);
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
                    SetChartStatus("⚠ SDK 로드 실패", "SDK 로드 실패 · NEXORA.dll이 준비되지 않았습니다.", isWarning: true);
                    return false;
                }
            }

            string? pathError = ValidateSingleChartPaths(s101);
            if (pathError is not null)
            {
                await ClearEncSceneAsync();
                SetChartStatus("⚠ 경로 오류", $"경로 오류 · {pathError}", isWarning: true);
                return false;
            }

            SetChartStatus("단일 셀 여는 중…", $"S-101 셀 여는 중: {Path.GetFileName(s101.SingleChart!)} ...");

            NexoraChartQueryResponse response = await _nexoraSession.OpenSingleChartAndQueryAsync(
                s101.FeatureCatalogue!,
                s101.PortrayalCatalogue!,
                s101.SingleChart!);

            S101ChartScene scene = await Task.Run(() => S101ChartQueryParser.Parse(response.RawJson));
            Vector3D buildOrigin = _globe.CurrentOriginOffset;
            EncLayerBuildResult built = await Task.Run(() => EncLayerBuilder.Build(scene, buildOrigin));

            _currentScene = scene;
            _buoyTargets = built.BuoyTargets;
            _currentCurvedChartModel = null;
            _lastPlanarBitmap = null;
            _lastRenderPatch = null;
            _lastRenderedEffectiveBounds = null;
            ClearInspectionSelection();
            _lastLoadedSelectionBounds = null;
            _globe.SetChartContent(null, default);
            _globe.SetEncContent(_chartLayerVisible ? built.Model : null, buildOrigin);
            FocusChartMenuItem.IsEnabled = scene.Bounds is not null;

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
                SetChartStatus(
                    $"단일 셀 {cellLabel} · 표시 객체 없음",
                    $"셀 {cellLabel} 열림 · 표시할 해안선/부표 없음 (전체 {scene.Objects.Count}개 · 미해석 {scene.UnavailableCount} · 비공간 {scene.NonSpatialCount})");
            }
            else
            {
                SetChartStatus(
                    $"단일 셀 {cellLabel} ({scene.Objects.Count}객체)",
                    $"NEXORA {response.SdkVersion} · 셀 {cellLabel} · 전체 {scene.Objects.Count}개 " +
                    $"(해안선 {built.CoastlineCount}, 부표 {built.BuoyCount} · 미해석 {scene.UnavailableCount}, 비공간 {scene.NonSpatialCount}) · 단순 지오메트리 표현");
            }

            return true;
        }
        catch (Exception error) when (error is NexoraException or InvalidDataException or InvalidOperationException or IOException)
        {
            await ClearEncSceneAsync();
            SetChartStatus("⚠ 단일 셀 열기 실패", $"S-101 열기 실패 · {error.Message} · 기존 ENC 레이어 초기화됨", isWarning: true);
            return false;
        }
        finally
        {
            _isLoadingChart = false;
            SetChartLoadingIndicator(false);
        }
    }

    private void CacheVerifiedCoverage(S101SceneDiagnostics diag, S101ChartScene scene, NxGeoBounds queriedBounds)
    {
        if (diag.CommittedCells is not { Count: > 0 } committed)
            return;

        foreach (S101CommittedCellInfo cell in committed)
        {
            var covAndBuoys = scene.Objects
                .Where(o => string.Equals(o.DatasetId, cell.DatasetId, StringComparison.Ordinal) &&
                            (string.Equals(o.FeatureCode, "DataCoverage", StringComparison.Ordinal) ||
                             o.FeatureCode.Contains("Buoy", StringComparison.Ordinal)))
                .ToList();
            if (!covAndBuoys.Any(o => string.Equals(o.FeatureCode, "DataCoverage", StringComparison.Ordinal)))
                continue;

            var key = (cell.DatasetId, cell.Edition, cell.Updates);
            // 더 넓은 범위로 이미 검증된 커버리지 캐시가 있으면 좁은 뷰 조회로 축소 덮어쓰기하지 않는다.
            if (_verifiedCoverageCache.TryGetValue(key, out var existing) &&
                BoundsContains(existing.QueriedBounds, queriedBounds))
            {
                continue;
            }

            _verifiedCoverageCache[key] = (queriedBounds, covAndBuoys);
        }
    }

    private void ClearVisualSceneOnly()
    {
        _sceneGeneration++;
        _soundingRequestId++;
        _currentScene = null;
        _currentCurvedChartModel = null;
        _lastPlanarBitmap = null;
        _lastRenderPatch = null;
        _lastRenderedEffectiveBounds = null;
        _buoyTargets = Array.Empty<BuoyPickTarget>();
        ClearInspectionSelection();
        _globe.SetChartContent(null, default);
        _globe.SetEncContent(null, default);
        FocusChartMenuItem.IsEnabled = false;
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

    internal RenderTargetBitmap RenderFullWindowBitmap(int width, int height)
    {
        var target = (UIElement)Content;
        target.Measure(new Size(width, height));
        target.Arrange(new Rect(0, 0, width, height));
        target.UpdateLayout();
        var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(target);
        return frame;
    }

    internal void CheckGlobe()
    {
        if (_globe.Longitude != Settings.Viewer.Longitude || _globe.Latitude != Settings.Viewer.Latitude
            || _globe.Distance != Settings.Viewer.Distance || _globe.TiltDegrees != 0.0)
            throw new InvalidOperationException("설정의 초기 카메라 위치가 적용되지 않았습니다.");

        if (_globe.TextureWidth is not (21600 or 5400) || GlobeViewport.Children.Count != 4)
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
