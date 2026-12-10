using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace S100Viewer.Global.NexoraInterop;

public sealed class NexoraException : Exception
{
    public NexoraResult ResultCode { get; }
    public string? SdkDiagnostic { get; }

    public NexoraException(NexoraResult resultCode, string message, string? sdkDiagnostic = null)
        : base(string.IsNullOrWhiteSpace(sdkDiagnostic) ? message : $"{message} ({sdkDiagnostic})")
    {
        ResultCode = resultCode;
        SdkDiagnostic = sdkDiagnostic;
    }
}

public sealed record NexoraChartQueryResponse(
    string RawJson,
    string SdkVersion,
    uint AbiVersion,
    NexoraCapabilities Capabilities);

public sealed record SoundingObservation(
    uint CellIndex,
    uint MinimumDisplayScale,
    double DepthMeters,
    double DistanceMeters,
    double LongitudeDegrees,
    double LatitudeDegrees,
    string DatasetId);

public sealed record ProtectedExchangeOptions(
    string PermitPath,
    string PermitSignaturePath,
    string TrustRootPath,
    string OemModulePath);

public sealed record PreparedCacheConfig(
    bool Enabled,
    uint MaximumMebibytes,
    string DirectoryPath);

public sealed record RenderPatchData(
    int Width,
    int Height,
    byte[] BgraPixels,
    NxGeoBounds EffectiveBounds,
    int GridSize,
    GeoPoint[] GridGeoPoints,
    uint ProjectionType,
    double GroundMetersPerPixel,
    double EffectiveDisplayScale,
    double RenderMilliseconds,
    uint PortrayalFallbacks,
    double RequestedDisplayScale = 0,
    int FallbackCount = 0,
    uint DisplayMode = 0);

public sealed record NexoraExchangeTelemetry(
    double SelectCellsMs,
    double LoadSceneMs,
    double RenderPatchMs,
    double SceneInfoMs,
    double QueryObjectsMs,
    int QueryCallCount,
    int SceneLimitCount,
    int MaxSubdivisionDepth,
    long QueryJsonBytes);

public sealed record NexoraExchangeSceneResponse(
    bool HasCells,
    uint CandidateCellCount,
    uint SelectedCells,
    uint AppliedUpdates,
    uint ExcludedUnpermitted,
    uint PortrayalFallbacks,
    IReadOnlyList<string>? RawObjectsJsonPages,
    string? RawSceneInfoJson,
    RenderPatchData? RenderPatch,
    string SdkVersion,
    uint AbiVersion,
    NexoraExchangeTelemetry? Telemetry = null,
    IReadOnlyList<byte[]>? RawObjectsUtf8Pages = null);

/// <summary>
/// NEXORA DLL을 로드하고 전용 STA 스레드에서 NxContext 수명을 관리하는 세션.
/// 모든 공개 C ABI 호출은 DLL 핸들이 살아 있는 동안 Context 생성 스레드에서만 수행한다.
/// </summary>
public sealed class NexoraChartSession : IDisposable
{
    private readonly IntPtr _library;
    private readonly NexoraNative.NxGetVersion _getVersion;
    private readonly NexoraNative.NxGetResultMessage _getResultMessage;
    private readonly NexoraNative.NxGetCapabilities _getCapabilities;
    private readonly NexoraNative.NxCreateContext _createContext;
    private readonly NexoraNative.NxDestroyContext _destroyContext;
    private readonly NexoraNative.NxGetLastError _getLastError;
    private readonly NexoraNative.NxOpenChart _openChart;
    private readonly NexoraNative.NxCloseChart _closeChart;
    private readonly NexoraNative.NxQueryLoadedChartObjects _queryLoadedChartObjects;
    private readonly NexoraNative.NxFindNearestSounding _findNearestSounding;
    private readonly NexoraNative.NxSelectS101Cells _selectS101Cells;
    private readonly NexoraNative.NxLoadExchangeScene _loadExchangeScene;
    private readonly NexoraNative.NxGetSceneInfo _getSceneInfo;
    private readonly NexoraNative.NxSetPart15TrustRootPath _setPart15TrustRootPath;
    private readonly NexoraNative.NxSetPart15OemOperations _setPart15OemOperations;
    private readonly NexoraNative.NxSetDisplayMode _setDisplayMode;
    private readonly NexoraNative.NxSetViewBounds _setViewBounds;
    private readonly NexoraNative.NxGetViewBounds _getViewBounds;
    private readonly NexoraNative.NxRenderChart _renderChart;
    private readonly NexoraNative.NxGetPlanarCamera _getPlanarCamera;
    private readonly NexoraNative.NxScreenToGeo _screenToGeo;
    private readonly NexoraNative.NxGeoToScreen _geoToScreen;
    private readonly NexoraNative.NxGetDisplayScale _getDisplayScale;
    private readonly NexoraNative.NxSetDisplayScale _setDisplayScale;
    private readonly NexoraNative.NxSetViewCenter _setViewCenter;
    private readonly NexoraNative.NxSetPreparedCacheOptions _setPreparedCacheOptions;
    private readonly NexoraNative.NxClearPreparedCache _clearPreparedCache;
    private readonly NexoraNative.NxGetDisplayMode _getDisplayMode;
    private readonly NexoraNative.NxGetRenderBackend _getRenderBackend;

    private readonly BlockingCollection<Action> _workQueue = new();
    private readonly Thread _ownerThread;
    private readonly ManualResetEventSlim _initialized = new(false);

    private Exception? _initError;
    private IntPtr _context;
    private IntPtr _oemLibrary;
    private string? _boundOemPath;
    private bool _hasOpenChart;
    private int _lastRenderedWidth;
    private int _lastRenderedHeight;
    private uint _displayMode;
    private bool _disposed;

    public string LibraryPath { get; }
    public string SdkVersion { get; }
    public uint AbiVersion { get; }
    public NexoraCapabilities Capabilities { get; }
    public uint DisplayMode => _displayMode;

    public NexoraChartSession(string libraryPath)
    {
        if (!Path.IsPathFullyQualified(libraryPath))
            throw new ArgumentException("NEXORA.dll의 절대 경로를 지정하세요.", nameof(libraryPath));

        NexoraNative.VerifyAbiLayout();
        LibraryPath = libraryPath;

        _library = NativeLibrary.Load(
            libraryPath,
            typeof(NexoraChartSession).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.SafeDirectories);

        try
        {
            var getAbiVersion = GetExport<NexoraNative.NxGetAbiVersion>("nxGetAbiVersion");
            AbiVersion = getAbiVersion();
            if (AbiVersion != NexoraNative.SupportedAbiVersion)
                throw new InvalidOperationException(
                    $"지원 ABI는 {NexoraNative.SupportedAbiVersion}이며 DLL의 ABI는 {AbiVersion}입니다.");

            _getVersion = GetExport<NexoraNative.NxGetVersion>("nxGetVersion");
            SdkVersion = Marshal.PtrToStringUTF8(_getVersion())
                ?? throw new InvalidOperationException("NEXORA 버전 문자열을 읽지 못했습니다.");

            _getResultMessage = GetExport<NexoraNative.NxGetResultMessage>("nxGetResultMessage");
            _getCapabilities = GetExport<NexoraNative.NxGetCapabilities>("nxGetCapabilities");
            Capabilities = (NexoraCapabilities)_getCapabilities();

            _createContext = GetExport<NexoraNative.NxCreateContext>("nxCreateContext");
            _destroyContext = GetExport<NexoraNative.NxDestroyContext>("nxDestroyContext");
            _getLastError = GetExport<NexoraNative.NxGetLastError>("nxGetLastError");
            _openChart = GetExport<NexoraNative.NxOpenChart>("nxOpenChart");
            _closeChart = GetExport<NexoraNative.NxCloseChart>("nxCloseChart");
            _queryLoadedChartObjects = GetExport<NexoraNative.NxQueryLoadedChartObjects>("nxQueryLoadedChartObjects");
            _findNearestSounding = GetExport<NexoraNative.NxFindNearestSounding>("nxFindNearestSounding");
            _selectS101Cells = GetExport<NexoraNative.NxSelectS101Cells>("nxSelectS101Cells");
            _loadExchangeScene = GetExport<NexoraNative.NxLoadExchangeScene>("nxLoadExchangeScene");
            _getSceneInfo = GetExport<NexoraNative.NxGetSceneInfo>("nxGetSceneInfo");
            _setPart15TrustRootPath = GetExport<NexoraNative.NxSetPart15TrustRootPath>("nxSetPart15TrustRootPath");
            _setPart15OemOperations = GetExport<NexoraNative.NxSetPart15OemOperations>("nxSetPart15OemOperations");
            _setDisplayMode = GetExport<NexoraNative.NxSetDisplayMode>("nxSetDisplayMode");
            _setViewBounds = GetExport<NexoraNative.NxSetViewBounds>("nxSetViewBounds");
            _getViewBounds = GetExport<NexoraNative.NxGetViewBounds>("nxGetViewBounds");
            _renderChart = GetExport<NexoraNative.NxRenderChart>("nxRenderChart");
            _getPlanarCamera = GetExport<NexoraNative.NxGetPlanarCamera>("nxGetPlanarCamera");
            _screenToGeo = GetExport<NexoraNative.NxScreenToGeo>("nxScreenToGeo");
            _geoToScreen = GetExport<NexoraNative.NxGeoToScreen>("nxGeoToScreen");
            _getDisplayScale = GetExport<NexoraNative.NxGetDisplayScale>("nxGetDisplayScale");
            _setDisplayScale = GetExport<NexoraNative.NxSetDisplayScale>("nxSetDisplayScale");
            _setViewCenter = GetExport<NexoraNative.NxSetViewCenter>("nxSetViewCenter");
            _setPreparedCacheOptions = GetExport<NexoraNative.NxSetPreparedCacheOptions>("nxSetPreparedCacheOptions");
            _clearPreparedCache = GetExport<NexoraNative.NxClearPreparedCache>("nxClearPreparedCache");
            _getDisplayMode = GetExport<NexoraNative.NxGetDisplayMode>("nxGetDisplayMode");
            _getRenderBackend = GetExport<NexoraNative.NxGetRenderBackend>("nxGetRenderBackend");

            _ownerThread = new Thread(OwnerThreadLoop)
            {
                IsBackground = true,
                Name = "NexoraContextOwner"
            };
            _ownerThread.SetApartmentState(ApartmentState.STA);
            _ownerThread.Start();
            _initialized.Wait();

            if (_initError is not null)
                throw _initError;
        }
        catch
        {
            CleanupOnConstructionFailure();
            throw;
        }
    }

    private T GetExport<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    private void OwnerThreadLoop()
    {
        try
        {
            var options = new NxContextOptions
            {
                StructSize = (uint)Marshal.SizeOf<NxContextOptions>(),
                AbiVersion = NexoraNative.SupportedAbiVersion,
                Flags = 0,
                Reserved = 0,
            };

            int result = _createContext(ref options, out _context);
            if (result != (int)NexoraResult.Ok || _context == IntPtr.Zero)
            {
                string msg = GetResultMessageText(result);
                _initError = new NexoraException((NexoraResult)result, $"nxCreateContext 실패: {msg}");
                return;
            }
        }
        catch (Exception ex)
        {
            _initError = ex;
        }
        finally
        {
            _initialized.Set();
        }

        if (_initError is not null)
            return;

        try
        {
            foreach (Action work in _workQueue.GetConsumingEnumerable())
            {
                work();
            }
        }
        finally
        {
            if (_context != IntPtr.Zero)
            {
                if (_hasOpenChart)
                {
                    _ = _closeChart(_context);
                    _hasOpenChart = false;
                }
                _ = _destroyContext(_context);
                _context = IntPtr.Zero;
            }
        }
    }

    public Task<NexoraChartQueryResponse> OpenSingleChartAndQueryAsync(
        string featureCataloguePath,
        string portrayalCataloguePath,
        string chartPath,
        NxGeoBounds? queryBounds = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource<NexoraChartQueryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                OpenChartOnOwnerThread(featureCataloguePath, portrayalCataloguePath, chartPath);
                NxGeoBounds bounds = queryBounds ?? NxGeoBounds.Create(-180.0, -90.0, 180.0, 90.0);
                string json = QueryLoadedChartObjectsOnOwnerThread(bounds);
                tcs.SetResult(new NexoraChartQueryResponse(json, SdkVersion, AbiVersion, Capabilities));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task ConfigurePreparedCacheAsync(PreparedCacheConfig config)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                if (config.Enabled)
                {
                    if (string.IsNullOrWhiteSpace(config.DirectoryPath) || !Path.IsPathFullyQualified(config.DirectoryPath))
                        throw new ArgumentException("준비 캐시 경로는 절대 경로여야 합니다.", nameof(config));
                    Directory.CreateDirectory(config.DirectoryPath);
                }

                IntPtr dirPtr = config.Enabled ? Marshal.StringToCoTaskMemUTF8(config.DirectoryPath) : IntPtr.Zero;
                try
                {
                    var opt = new NxPreparedCacheOptions
                    {
                        StructSize = (uint)Marshal.SizeOf<NxPreparedCacheOptions>(),
                        Enabled = config.Enabled ? 1u : 0u,
                        MaximumMebibytes = Math.Clamp(config.MaximumMebibytes, 1u, 4096u),
                        Reserved = 0,
                        DirectoryPath = dirPtr,
                    };
                    ThrowIfFailed(_setPreparedCacheOptions(_context, in opt), "nxSetPreparedCacheOptions");
                }
                finally
                {
                    if (dirPtr != IntPtr.Zero)
                        Marshal.FreeCoTaskMem(dirPtr);
                }
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task ClearPreparedCacheAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                ThrowIfFailed(_clearPreparedCache(_context), "nxClearPreparedCache");
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task SetDisplayModeAsync(uint mode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (mode > 2u)
            throw new ArgumentOutOfRangeException(nameof(mode), "표시 모드는 0(DisplayBase), 1(StandardDisplay), 2(OtherInformation) 중 하나여야 합니다.");

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                _displayMode = mode;
                if (_hasOpenChart)
                    ThrowIfFailed(_setDisplayMode(_context, mode), "nxSetDisplayMode");
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task<string> QueryLoadedChartObjectsAsync(NxGeoBounds bounds, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                tcs.SetResult(QueryLoadedChartObjectsOnOwnerThread(bounds));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task<NexoraExchangeSceneResponse> LoadExchangeSceneAndQueryAsync(
        string featureCataloguePath,
        string portrayalCataloguePath,
        string baseCataloguePath,
        string? updateCataloguePath,
        NxGeoBounds selectionBounds,
        NxGeoBounds queryBounds,
        uint maximumCells = 4,
        ProtectedExchangeOptions? protectedOptions = null,
        bool renderPortrayalPatch = false,
        int renderWidth = 1024,
        int renderHeight = 1024,
        CancellationToken cancellationToken = default,
        NxGeoBounds? renderBoundsOverride = null,
        GeoPoint? targetCenterGeo = null,
        double? targetDisplayScale = null,
        IReadOnlySet<(string DatasetId, uint Edition, uint Updates)>? cachedCoverageKeys = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource<NexoraExchangeSceneResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (protectedOptions is not null)
                {
                    ConfigurePart15OnOwnerThread(protectedOptions.TrustRootPath, protectedOptions.OemModulePath);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var swSel = System.Diagnostics.Stopwatch.StartNew();
                uint candidateCount = CountCandidateCellsOnOwnerThread(baseCataloguePath, selectionBounds, maximumCells);
                swSel.Stop();
                if (candidateCount == 0)
                {
                    if (_hasOpenChart)
                    {
                        _ = _closeChart(_context);
                        _hasOpenChart = false;
                        _lastRenderedWidth = 0;
                        _lastRenderedHeight = 0;
                    }
                    tcs.SetResult(new NexoraExchangeSceneResponse(
                        HasCells: false,
                        CandidateCellCount: 0,
                        SelectedCells: 0,
                        AppliedUpdates: 0,
                        ExcludedUnpermitted: 0,
                        PortrayalFallbacks: 0,
                        RawObjectsJsonPages: null,
                        RawSceneInfoJson: null,
                        RenderPatch: null,
                        SdkVersion,
                        AbiVersion));
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();

                var swLoad = System.Diagnostics.Stopwatch.StartNew();
                if (renderPortrayalPatch && _hasOpenChart && targetCenterGeo is { } preCenter && targetDisplayScale is { } preScale && preScale > 0)
                {
                    _ = _setViewCenter(_context, preCenter.LongitudeDegrees, preCenter.LatitudeDegrees);
                    _ = _setDisplayScale(_context, Math.Max(100.0, preScale));
                }
                NxSceneReport report = LoadExchangeSceneOnOwnerThread(
                    featureCataloguePath, portrayalCataloguePath, baseCataloguePath, updateCataloguePath,
                    selectionBounds, maximumCells, protectedOptions, renderPortrayalPatch ? 1u : 0u);
                swLoad.Stop();

                cancellationToken.ThrowIfCancellationRequested();

                RenderPatchData? renderPatch = null;
                NxGeoBounds effectiveQueryBounds = queryBounds;
                double renderPatchMs = 0;
                if (renderPortrayalPatch)
                {
                    NxGeoBounds patchBounds = renderBoundsOverride ?? queryBounds;
                    var swRender = System.Diagnostics.Stopwatch.StartNew();
                    renderPatch = RenderChartPatchOnOwnerThread(
                        patchBounds,
                        renderWidth,
                        renderHeight,
                        report.PortrayalFallbacks,
                        targetCenterGeo,
                        targetDisplayScale);
                    swRender.Stop();
                    renderPatchMs = swRender.Elapsed.TotalMilliseconds;
                    if (renderBoundsOverride is null)
                        effectiveQueryBounds = renderPatch.EffectiveBounds;
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var swInfo = System.Diagnostics.Stopwatch.StartNew();
                string sceneInfoJson = QuerySceneInfoOnOwnerThread();
                swInfo.Stop();

                bool canReuseVerifiedCoverage = false;
                if (renderPortrayalPatch && cachedCoverageKeys is { Count: > 0 })
                {
                    S101SceneDiagnostics preDiag = S101SceneDiagnostics.Parse(sceneInfoJson);
                    if (preDiag.CommittedCells is { Count: > 0 } committed &&
                        committed.All(c => cachedCoverageKeys.Contains((c.DatasetId, c.Edition, c.Updates))))
                    {
                        canReuseVerifiedCoverage = true;
                    }
                }

                var swQuery = System.Diagnostics.Stopwatch.StartNew();
                var queryStats = new QuerySubdivisionStats();
                IReadOnlyList<string>? objectsJsonPages = null;
                IReadOnlyList<byte[]>? objectsUtf8Pages = null;
                if (!canReuseVerifiedCoverage)
                {
                    if (renderPortrayalPatch)
                    {
                        objectsUtf8Pages = QueryChartObjectsUtf8WithSubdivisionOnOwnerThread(effectiveQueryBounds, maxDepth: 3, queryStats);
                    }
                    else
                    {
                        objectsJsonPages = QueryChartObjectsWithSubdivisionOnOwnerThread(effectiveQueryBounds, maxDepth: 3, queryStats);
                    }
                }
                swQuery.Stop();

                var telemetry = new NexoraExchangeTelemetry(
                    SelectCellsMs: swSel.Elapsed.TotalMilliseconds,
                    LoadSceneMs: swLoad.Elapsed.TotalMilliseconds,
                    RenderPatchMs: renderPatchMs,
                    SceneInfoMs: swInfo.Elapsed.TotalMilliseconds,
                    QueryObjectsMs: swQuery.Elapsed.TotalMilliseconds,
                    QueryCallCount: queryStats.CallCount,
                    SceneLimitCount: queryStats.SceneLimitCount,
                    MaxSubdivisionDepth: queryStats.MaxDepthReached,
                    QueryJsonBytes: queryStats.TotalBytes);

                tcs.SetResult(new NexoraExchangeSceneResponse(
                    HasCells: true,
                    CandidateCellCount: candidateCount,
                    SelectedCells: report.SelectedCells,
                    AppliedUpdates: report.AppliedUpdates,
                    ExcludedUnpermitted: report.ExcludedUnpermitted,
                    PortrayalFallbacks: report.PortrayalFallbacks,
                    RawObjectsJsonPages: objectsJsonPages,
                    RawSceneInfoJson: sceneInfoJson,
                    RenderPatch: renderPatch,
                    SdkVersion,
                    AbiVersion,
                    telemetry,
                    objectsUtf8Pages));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task<RenderPatchData> RenderChartPatchAsync(
        NxGeoBounds targetBounds,
        int width = 1024,
        int height = 1024,
        CancellationToken cancellationToken = default,
        GeoPoint? targetCenterGeo = null,
        double? targetDisplayScale = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource<RenderPatchData>(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_hasOpenChart)
                    throw new InvalidOperationException("열린 해도가 없습니다.");

                tcs.SetResult(RenderChartPatchOnOwnerThread(
                    targetBounds, width, height, 0, targetCenterGeo, targetDisplayScale));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task<SoundingObservation?> FindNearestSoundingAsync(
        double longitudeDegrees,
        double latitudeDegrees,
        double maximumDistanceMeters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource<SoundingObservation?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                if (!_hasOpenChart)
                {
                    tcs.SetResult(null);
                    return;
                }

                tcs.SetResult(FindNearestSoundingOnOwnerThread(longitudeDegrees, latitudeDegrees, maximumDistanceMeters));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task CloseChartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _workQueue.Add(() =>
        {
            try
            {
                if (_hasOpenChart)
                {
                    int closeResult = _closeChart(_context);
                    _hasOpenChart = false;
                    ThrowIfFailed(closeResult, "nxCloseChart");
                }
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    private void OpenChartOnOwnerThread(string fcPath, string pcPath, string chartPath)
    {
        if (_hasOpenChart)
        {
            int closeResult = _closeChart(_context);
            _hasOpenChart = false;
            ThrowIfFailed(closeResult, "nxCloseChart");
        }

        IntPtr fcPtr = Marshal.StringToCoTaskMemUTF8(fcPath);
        IntPtr pcPtr = Marshal.StringToCoTaskMemUTF8(pcPath);
        IntPtr chartPtr = Marshal.StringToCoTaskMemUTF8(chartPath);
        try
        {
            int openResult = _openChart(_context, fcPtr, pcPtr, chartPtr);
            ThrowIfFailed(openResult, "nxOpenChart");
            _hasOpenChart = true;
        }
        finally
        {
            Marshal.FreeCoTaskMem(fcPtr);
            Marshal.FreeCoTaskMem(pcPtr);
            Marshal.FreeCoTaskMem(chartPtr);
        }
    }

    private byte[]? _reusableQueryBuffer;

    private string QueryLoadedChartObjectsOnOwnerThread(NxGeoBounds bounds)
    {
        if (!Capabilities.HasFlag(NexoraCapabilities.S101ChartQuery))
            throw new InvalidOperationException("현재 NEXORA.dll이 NX_CAP_S101_CHART_QUERY 기능을 보고하지 않습니다.");

        return ReadUtf8QueryBufferFast(
            "nxQueryLoadedChartObjects",
            (byte[]? buf, uint cap, out uint req) => _queryLoadedChartObjects(_context, in bounds, buf, cap, out req));
    }

    private byte[] QueryLoadedChartObjectsUtf8OnOwnerThread(NxGeoBounds bounds)
    {
        if (!Capabilities.HasFlag(NexoraCapabilities.S101ChartQuery))
            throw new InvalidOperationException("현재 NEXORA.dll이 NX_CAP_S101_CHART_QUERY 기능을 보고하지 않습니다.");

        return ReadUtf8QueryBytesFast(
            "nxQueryLoadedChartObjects",
            (byte[]? buf, uint cap, out uint req) => _queryLoadedChartObjects(_context, in bounds, buf, cap, out req));
    }

    private string ReadUtf8QueryBufferFast(string apiName, Utf8QueryCallback callback)
    {
        byte[] bytes = ReadUtf8QueryBytesFast(apiName, callback);
        return Encoding.UTF8.GetString(bytes);
    }

    private byte[] ReadUtf8QueryBytesFast(string apiName, Utf8QueryCallback callback)
    {
        _reusableQueryBuffer ??= new byte[32 * 1024 * 1024];

        while (true)
        {
            int readResult = callback(_reusableQueryBuffer, (uint)_reusableQueryBuffer.Length, out uint writtenOrRequired);
            if (readResult == (int)NexoraResult.BufferTooSmall)
            {
                if (writtenOrRequired <= (uint)_reusableQueryBuffer.Length)
                    throw new NexoraException(NexoraResult.BufferTooSmall, $"{apiName} 버퍼 크기가 부족합니다.");
                _reusableQueryBuffer = new byte[writtenOrRequired];
                continue;
            }

            ThrowIfFailed(readResult, $"{apiName}(read)");
            int length = Array.IndexOf(_reusableQueryBuffer, (byte)0, 0, (int)Math.Min(writtenOrRequired + 1, (uint)_reusableQueryBuffer.Length));
            if (length < 0)
                length = (int)Math.Min(writtenOrRequired, (uint)_reusableQueryBuffer.Length);
            var slice = new byte[length];
            Buffer.BlockCopy(_reusableQueryBuffer, 0, slice, 0, length);
            return slice;
        }
    }

    private string QuerySceneInfoOnOwnerThread() =>
        ReadUtf8QueryBuffer(
            "nxGetSceneInfo",
            (byte[]? buf, uint cap, out uint req) => _getSceneInfo(_context, buf, cap, out req));

    private delegate int Utf8QueryCallback(byte[]? buffer, uint capacity, out uint requiredBytes);

    private string ReadUtf8QueryBuffer(string apiName, Utf8QueryCallback callback)
    {
        uint required = 0;
        int sizeResult = callback(null, 0, out required);
        if (sizeResult != (int)NexoraResult.Ok && sizeResult != (int)NexoraResult.BufferTooSmall)
            ThrowIfFailed(sizeResult, $"{apiName}(size)");
        if (required == 0)
            return "{}";

        while (true)
        {
            byte[] buffer = new byte[required];
            int readResult = callback(buffer, (uint)buffer.Length, out uint writtenOrRequired);
            if (readResult == (int)NexoraResult.BufferTooSmall)
            {
                if (writtenOrRequired <= (uint)buffer.Length)
                    throw new NexoraException(NexoraResult.BufferTooSmall, $"{apiName} 버퍼 크기가 부족합니다.");
                required = writtenOrRequired;
                continue;
            }

            ThrowIfFailed(readResult, $"{apiName}(read)");
            int length = Array.IndexOf(buffer, (byte)0);
            if (length < 0)
                length = (int)Math.Min(writtenOrRequired, (uint)buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, length);
        }
    }

    private uint CountCandidateCellsOnOwnerThread(string cataloguePath, NxGeoBounds bounds, uint maximumCells)
    {
        IntPtr catPtr = Marshal.StringToCoTaskMemUTF8(cataloguePath);
        try
        {
            var cells = new NxS101CellInfo[maximumCells];
            uint cellSize = (uint)Marshal.SizeOf<NxS101CellInfo>();
            for (int i = 0; i < cells.Length; i++)
                cells[i].StructSize = cellSize;

            int r = _selectS101Cells(_context, catPtr, in bounds, maximumCells, cells, maximumCells, out uint count);
            if (r == (int)NexoraResult.NotFound)
                return 0;
            if (r == (int)NexoraResult.SceneLimit)
                return count;

            ThrowIfFailed(r, "nxSelectS101Cells");
            return count;
        }
        finally
        {
            Marshal.FreeCoTaskMem(catPtr);
        }
    }

    private void ConfigurePart15OnOwnerThread(string trustRootPath, string oemModulePath)
    {
        if (!Path.IsPathFullyQualified(trustRootPath))
            throw new ArgumentException("신뢰 루트 인증서의 절대 경로를 지정하세요.", nameof(trustRootPath));
        if (!Path.IsPathFullyQualified(oemModulePath))
            throw new ArgumentException("OEM 모듈 DLL의 절대 경로를 지정하세요.", nameof(oemModulePath));

        if (_oemLibrary == IntPtr.Zero)
        {
            IntPtr oemLib = NativeLibrary.Load(
                oemModulePath,
                typeof(NexoraChartSession).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.SafeDirectories);
            try
            {
                var getOemOps = Marshal.GetDelegateForFunctionPointer<NexoraNative.NxPart15GetOemOperations>(
                    NativeLibrary.GetExport(oemLib, "nxPart15GetOemOperations"));

                var ops = new NxPart15OemOperations
                {
                    StructSize = (uint)Marshal.SizeOf<NxPart15OemOperations>(),
                    Version = NexoraNative.Part15OemOperationsVersion,
                };
                int getResult = getOemOps(ref ops);
                if (getResult != (int)NexoraResult.Ok)
                {
                    string msg = GetResultMessageText(getResult);
                    throw new NexoraException((NexoraResult)getResult, $"nxPart15GetOemOperations 실패 [{(NexoraResult)getResult}]: {msg}");
                }
                if (ops.StructSize != (uint)Marshal.SizeOf<NxPart15OemOperations>() ||
                    ops.Version != NexoraNative.Part15OemOperationsVersion ||
                    ops.IssueUserPermit == IntPtr.Zero ||
                    ops.UnwrapDatasetKey == IntPtr.Zero)
                {
                    throw new InvalidOperationException("OEM 모듈이 유효한 Part 15 v1 연산 테이블을 반환하지 않았습니다.");
                }

                int setOemResult = _setPart15OemOperations(_context, in ops);
                ThrowIfFailed(setOemResult, "nxSetPart15OemOperations");

                _oemLibrary = oemLib;
                _boundOemPath = oemModulePath;
            }
            catch
            {
                NativeLibrary.Free(oemLib);
                throw;
            }
        }
        else if (!string.Equals(_boundOemPath, oemModulePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("이미 다른 OEM 모듈이 현재 Context에 바인딩되어 있습니다.");
        }

        IntPtr trustPtr = Marshal.StringToCoTaskMemUTF8(trustRootPath);
        try
        {
            int trustResult = _setPart15TrustRootPath(_context, trustPtr);
            ThrowIfFailed(trustResult, "nxSetPart15TrustRootPath");
        }
        finally
        {
            Marshal.FreeCoTaskMem(trustPtr);
        }
    }

    private NxSceneReport LoadExchangeSceneOnOwnerThread(
        string fcPath,
        string pcPath,
        string baseCataloguePath,
        string? updateCataloguePath,
        NxGeoBounds bounds,
        uint maximumCells,
        ProtectedExchangeOptions? protectedOptions,
        uint portrayalMode)
    {
        IntPtr fcPtr = Marshal.StringToCoTaskMemUTF8(fcPath);
        IntPtr pcPtr = Marshal.StringToCoTaskMemUTF8(pcPath);
        IntPtr basePtr = Marshal.StringToCoTaskMemUTF8(baseCataloguePath);
        IntPtr updPtr = string.IsNullOrWhiteSpace(updateCataloguePath)
            ? IntPtr.Zero
            : Marshal.StringToCoTaskMemUTF8(updateCataloguePath);
        IntPtr permitPtr = protectedOptions is null
            ? IntPtr.Zero
            : Marshal.StringToCoTaskMemUTF8(protectedOptions.PermitPath);
        IntPtr permitSigPtr = protectedOptions is null
            ? IntPtr.Zero
            : Marshal.StringToCoTaskMemUTF8(protectedOptions.PermitSignaturePath);

        try
        {
            var options = new NxExchangeSceneOptions
            {
                StructSize = (uint)Marshal.SizeOf<NxExchangeSceneOptions>(),
                Flags = protectedOptions is null ? 0u : NexoraNative.ProtectedOpenRequireTrustedSignature,
                MaximumCells = maximumCells,
                PortrayalMode = portrayalMode,
                Palette = 0,
                Reserved = 0,
                FeatureCataloguePath = fcPtr,
                PortrayalCataloguePath = pcPtr,
                BaseCataloguePath = basePtr,
                UpdateCataloguePath = updPtr,
                PermitPath = permitPtr,
                PermitSignaturePath = permitSigPtr,
                CredentialCallback = IntPtr.Zero,
                CredentialUserData = IntPtr.Zero,
                Bounds = bounds,
            };
            var report = new NxSceneReport
            {
                StructSize = (uint)Marshal.SizeOf<NxSceneReport>(),
            };

            int result = _loadExchangeScene(_context, in options, ref report);
            ThrowIfFailed(result, "nxLoadExchangeScene");
            _hasOpenChart = true;
            _lastRenderedWidth = 0;
            _lastRenderedHeight = 0;
            return report;
        }
        finally
        {
            Marshal.FreeCoTaskMem(fcPtr);
            Marshal.FreeCoTaskMem(pcPtr);
            Marshal.FreeCoTaskMem(basePtr);
            if (updPtr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(updPtr);
            if (permitPtr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(permitPtr);
            if (permitSigPtr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(permitSigPtr);
        }
    }

    private sealed class QuerySubdivisionStats
    {
        public int CallCount;
        public int SceneLimitCount;
        public int MaxDepthReached;
        public long TotalBytes;
    }

    private IReadOnlyList<byte[]> QueryChartObjectsUtf8WithSubdivisionOnOwnerThread(
        NxGeoBounds bounds,
        int maxDepth,
        QuerySubdivisionStats? stats = null)
    {
        var pages = new List<byte[]>();
        double lonSpan = bounds.EastLongitudeDegrees - bounds.WestLongitudeDegrees;
        double latSpan = bounds.NorthLatitudeDegrees - bounds.SouthLatitudeDegrees;
        // 조밀한 연안 다중 셀 구간(부산 1.038R 등)만 선분할하고, 희소한 광역(lonSpan >= 6도)은 단일 조회로 중복 직렬화를 피한다.
        if (lonSpan * latSpan >= 0.95 && lonSpan < 6.0)
        {
            if (lonSpan >= latSpan)
            {
                double midLon = (bounds.WestLongitudeDegrees + bounds.EastLongitudeDegrees) * 0.5;
                QueryUtf8Recursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, bounds.SouthLatitudeDegrees, midLon, bounds.NorthLatitudeDegrees), 1, maxDepth, pages, stats);
                QueryUtf8Recursive(NxGeoBounds.Create(midLon, bounds.SouthLatitudeDegrees, bounds.EastLongitudeDegrees, bounds.NorthLatitudeDegrees), 1, maxDepth, pages, stats);
            }
            else
            {
                double midLat = (bounds.SouthLatitudeDegrees + bounds.NorthLatitudeDegrees) * 0.5;
                QueryUtf8Recursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, bounds.SouthLatitudeDegrees, bounds.EastLongitudeDegrees, midLat), 1, maxDepth, pages, stats);
                QueryUtf8Recursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, midLat, bounds.EastLongitudeDegrees, bounds.NorthLatitudeDegrees), 1, maxDepth, pages, stats);
            }
        }
        else
        {
            QueryUtf8Recursive(bounds, 0, maxDepth, pages, stats);
        }
        return pages;
    }

    private void QueryUtf8Recursive(NxGeoBounds bounds, int depth, int maxDepth, List<byte[]> pages, QuerySubdivisionStats? stats)
    {
        if (stats is not null)
        {
            stats.CallCount++;
            if (depth > stats.MaxDepthReached)
                stats.MaxDepthReached = depth;
        }

        try
        {
            byte[] jsonBytes = QueryLoadedChartObjectsUtf8OnOwnerThread(bounds);
            if (stats is not null)
                stats.TotalBytes += jsonBytes.Length;
            pages.Add(jsonBytes);
        }
        catch (NexoraException ex) when (ex.ResultCode == NexoraResult.SceneLimit && depth < maxDepth)
        {
            if (stats is not null)
                stats.SceneLimitCount++;

            double lonSpan = bounds.EastLongitudeDegrees - bounds.WestLongitudeDegrees;
            double latSpan = bounds.NorthLatitudeDegrees - bounds.SouthLatitudeDegrees;
            if (lonSpan >= latSpan)
            {
                double midLon = (bounds.WestLongitudeDegrees + bounds.EastLongitudeDegrees) * 0.5;
                QueryUtf8Recursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, bounds.SouthLatitudeDegrees, midLon, bounds.NorthLatitudeDegrees), depth + 1, maxDepth, pages, stats);
                QueryUtf8Recursive(NxGeoBounds.Create(midLon, bounds.SouthLatitudeDegrees, bounds.EastLongitudeDegrees, bounds.NorthLatitudeDegrees), depth + 1, maxDepth, pages, stats);
            }
            else
            {
                double midLat = (bounds.SouthLatitudeDegrees + bounds.NorthLatitudeDegrees) * 0.5;
                QueryUtf8Recursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, bounds.SouthLatitudeDegrees, bounds.EastLongitudeDegrees, midLat), depth + 1, maxDepth, pages, stats);
                QueryUtf8Recursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, midLat, bounds.EastLongitudeDegrees, bounds.NorthLatitudeDegrees), depth + 1, maxDepth, pages, stats);
            }
        }
    }

    private IReadOnlyList<string> QueryChartObjectsWithSubdivisionOnOwnerThread(
        NxGeoBounds bounds,
        int maxDepth,
        QuerySubdivisionStats? stats = null)
    {
        var pages = new List<string>();
        QueryRecursive(bounds, 0, maxDepth, pages, stats);
        return pages;
    }

    private void QueryRecursive(NxGeoBounds bounds, int depth, int maxDepth, List<string> pages, QuerySubdivisionStats? stats)
    {
        if (stats is not null)
        {
            stats.CallCount++;
            if (depth > stats.MaxDepthReached)
                stats.MaxDepthReached = depth;
        }

        try
        {
            string json = QueryLoadedChartObjectsOnOwnerThread(bounds);
            if (stats is not null)
                stats.TotalBytes += Encoding.UTF8.GetByteCount(json);
            pages.Add(json);
        }
        catch (NexoraException ex) when (ex.ResultCode == NexoraResult.SceneLimit && depth < maxDepth)
        {
            if (stats is not null)
                stats.SceneLimitCount++;

            double lonSpan = bounds.EastLongitudeDegrees - bounds.WestLongitudeDegrees;
            double latSpan = bounds.NorthLatitudeDegrees - bounds.SouthLatitudeDegrees;
            if (lonSpan >= latSpan)
            {
                double midLon = (bounds.WestLongitudeDegrees + bounds.EastLongitudeDegrees) * 0.5;
                QueryRecursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, bounds.SouthLatitudeDegrees, midLon, bounds.NorthLatitudeDegrees), depth + 1, maxDepth, pages, stats);
                QueryRecursive(NxGeoBounds.Create(midLon, bounds.SouthLatitudeDegrees, bounds.EastLongitudeDegrees, bounds.NorthLatitudeDegrees), depth + 1, maxDepth, pages, stats);
            }
            else
            {
                double midLat = (bounds.SouthLatitudeDegrees + bounds.NorthLatitudeDegrees) * 0.5;
                QueryRecursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, bounds.SouthLatitudeDegrees, bounds.EastLongitudeDegrees, midLat), depth + 1, maxDepth, pages, stats);
                QueryRecursive(NxGeoBounds.Create(bounds.WestLongitudeDegrees, midLat, bounds.EastLongitudeDegrees, bounds.NorthLatitudeDegrees), depth + 1, maxDepth, pages, stats);
            }
        }
    }

    private RenderPatchData RenderChartPatchOnOwnerThread(
        NxGeoBounds targetBounds,
        int width,
        int height,
        uint portrayalFallbacks,
        GeoPoint? targetCenterGeo = null,
        double? targetDisplayScale = null)
    {
        if (width < 1 || width > 4096 || height < 1 || height > 4096)
            throw new ArgumentOutOfRangeException(nameof(width), "렌더 크기는 1~4096 픽셀이어야 합니다.");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        ThrowIfFailed(_setDisplayMode(_context, _displayMode), "nxSetDisplayMode");

        uint w = (uint)width;
        uint h = (uint)height;
        uint stride = w * 4u;
        ulong bufferSize = (ulong)h * stride;
        byte[] pixels = new byte[bufferSize];

        // nxSetViewBounds / nxSetDisplayScale는 동일 크기의 선행 렌더가 이미 있으면 초기 nxRenderChart를 생략해 중복 비용을 줄인다.
        if (_lastRenderedWidth != width || _lastRenderedHeight != height)
        {
            ThrowIfFailed(_renderChart(_context, w, h, stride, pixels, bufferSize), "nxRenderChart(init)");
            _lastRenderedWidth = width;
            _lastRenderedHeight = height;
        }

        double requestedScale = 0;
        int fallbackCount = 0;
        if (targetCenterGeo is { } center && targetDisplayScale is { } reqScale && reqScale > 0)
        {
            requestedScale = Math.Max(100.0, reqScale);
            fallbackCount = RenderAtExplicitCenterAndScaleWithFallback(
                center.LongitudeDegrees, center.LatitudeDegrees, requestedScale, width, height, pixels, bufferSize);
        }
        else
        {
            double lonSpan = targetBounds.EastLongitudeDegrees - targetBounds.WestLongitudeDegrees;
            double latSpan = targetBounds.NorthLatitudeDegrees - targetBounds.SouthLatitudeDegrees;
            if (lonSpan < 0.01 || latSpan < 0.01)
            {
                fallbackCount = RenderAtCenterAndScaleWithFallback(targetBounds, width, height, pixels, bufferSize, out requestedScale);
            }
            else
            {
                ThrowIfFailed(_setViewBounds(_context, in targetBounds), "nxSetViewBounds");
                int r = _renderChart(_context, w, h, stride, pixels, bufferSize);
                if (r == (int)NexoraResult.Render)
                {
                    fallbackCount = RenderAtCenterAndScaleWithFallback(targetBounds, width, height, pixels, bufferSize, out requestedScale);
                }
                else
                {
                    ThrowIfFailed(r, "nxRenderChart(patch)");
                }
            }
        }

        var effectiveBounds = new NxGeoBounds { StructSize = (uint)Marshal.SizeOf<NxGeoBounds>() };
        ThrowIfFailed(_getViewBounds(_context, ref effectiveBounds), "nxGetViewBounds");

        var cam = new NxPlanarCameraInfo { StructSize = (uint)Marshal.SizeOf<NxPlanarCameraInfo>() };
        ThrowIfFailed(_getPlanarCamera(_context, ref cam), "nxGetPlanarCamera");
        _ = _getDisplayScale(_context, out double effectiveScale);
        if (requestedScale <= 0)
            requestedScale = effectiveScale;

        double effLonSpan = effectiveBounds.EastLongitudeDegrees - effectiveBounds.WestLongitudeDegrees;
        int gridSize = effLonSpan >= 5.0 ? 20 : 12;
        var grid = new GeoPoint[(gridSize + 1) * (gridSize + 1)];
        for (int iy = 0; iy <= gridSize; iy++)
        {
            double py = height * ((double)iy / gridSize);
            for (int ix = 0; ix <= gridSize; ix++)
            {
                double px = width * ((double)ix / gridSize);
                ThrowIfFailed(_screenToGeo(_context, px, py, out double lon, out double lat), "nxScreenToGeo");
                grid[iy * (gridSize + 1) + ix] = new GeoPoint(lon, lat);
            }
        }
        sw.Stop();

        return new RenderPatchData(
            width,
            height,
            pixels,
            effectiveBounds,
            gridSize,
            grid,
            cam.ProjectionType,
            cam.GroundMetersPerPixel,
            effectiveScale,
            sw.Elapsed.TotalMilliseconds,
            portrayalFallbacks,
            requestedScale,
            fallbackCount,
            _displayMode);
    }

    private int RenderAtCenterAndScaleWithFallback(
        NxGeoBounds targetBounds,
        int width,
        int height,
        byte[] pixels,
        ulong bufferSize,
        out double requestedScale)
    {
        double centerLon = (targetBounds.WestLongitudeDegrees + targetBounds.EastLongitudeDegrees) * 0.5;
        double centerLat = (targetBounds.SouthLatitudeDegrees + targetBounds.NorthLatitudeDegrees) * 0.5;
        double lonSpan = Math.Max(1e-6, targetBounds.EastLongitudeDegrees - targetBounds.WestLongitudeDegrees);
        double lonMeters = lonSpan * (Math.PI / 180.0) * 6_378_137.0 * Math.Cos(centerLat * Math.PI / 180.0);
        double metersPerPx = lonMeters / Math.Max(1, width);
        requestedScale = Math.Max(100.0, metersPerPx / 0.0002645833333333333);
        return RenderAtExplicitCenterAndScaleWithFallback(centerLon, centerLat, requestedScale, width, height, pixels, bufferSize);
    }

    private int RenderAtExplicitCenterAndScaleWithFallback(
        double centerLon,
        double centerLat,
        double requestedScale,
        int width,
        int height,
        byte[] pixels,
        ulong bufferSize)
    {
        uint w = (uint)width;
        uint h = (uint)height;
        uint stride = w * 4u;

        double[] candidates = requestedScale < 10000.0
            ? new[] { requestedScale, 250.0, 500.0, 1000.0, 2500.0, 5000.0, 10000.0 }
            : new[] { requestedScale };

        int lastResult = (int)NexoraResult.Render;
        int attempt = 0;
        foreach (double scale in candidates.Where(s => s >= requestedScale - 1e-6).Distinct())
        {
            ThrowIfFailed(_setViewCenter(_context, centerLon, centerLat), "nxSetViewCenter");
            ThrowIfFailed(_setDisplayScale(_context, scale), "nxSetDisplayScale");
            lastResult = _renderChart(_context, w, h, stride, pixels, bufferSize);
            if (lastResult == (int)NexoraResult.Ok)
                return attempt;
            if (lastResult != (int)NexoraResult.Render)
                ThrowIfFailed(lastResult, "nxRenderChart(patch)");
            attempt++;
        }

        ThrowIfFailed(lastResult, "nxRenderChart(patch)");
        return attempt;
    }

    private unsafe SoundingObservation? FindNearestSoundingOnOwnerThread(
        double longitudeDegrees,
        double latitudeDegrees,
        double maximumDistanceMeters)
    {
        if (!Capabilities.HasFlag(NexoraCapabilities.S101SoundingQuery))
            throw new InvalidOperationException("현재 NEXORA.dll이 NX_CAP_S101_SOUNDING_QUERY 기능을 보고하지 않습니다.");

        var info = new NxSoundingInfo
        {
            StructSize = (uint)Marshal.SizeOf<NxSoundingInfo>()
        };
        int result = _findNearestSounding(_context, longitudeDegrees, latitudeDegrees, maximumDistanceMeters, ref info);
        if (result == (int)NexoraResult.NotFound)
            return null;

        ThrowIfFailed(result, "nxFindNearestSounding");

        ReadOnlySpan<byte> rawDatasetId = MemoryMarshal.CreateReadOnlySpan(ref info.DatasetId[0], 96);
        int nulIndex = rawDatasetId.IndexOf((byte)0);
        if (nulIndex >= 0)
            rawDatasetId = rawDatasetId[..nulIndex];
        string datasetId = Encoding.UTF8.GetString(rawDatasetId);

        return new SoundingObservation(
            info.CellIndex,
            info.MinimumDisplayScale,
            info.DepthMeters,
            info.DistanceMeters,
            info.LongitudeDegrees,
            info.LatitudeDegrees,
            datasetId);
    }

    private void ThrowIfFailed(int result, string apiName)
    {
        if (result == (int)NexoraResult.Ok)
            return;

        string resultMessage = GetResultMessageText(result);
        string? lastError = TryReadLastErrorOnOwnerThread();
        throw new NexoraException((NexoraResult)result, $"{apiName} 실패 [{(NexoraResult)result}]: {resultMessage}", lastError);
    }

    private string GetResultMessageText(int result) =>
        Marshal.PtrToStringUTF8(_getResultMessage(result)) ?? $"오류 코드 {result}";

    private string? TryReadLastErrorOnOwnerThread()
    {
        if (_context == IntPtr.Zero)
            return null;

        int sizeResult = _getLastError(_context, null, 0, out uint required);
        if (sizeResult != (int)NexoraResult.Ok || required == 0)
            return null;

        byte[] buffer = new byte[required];
        int readResult = _getLastError(_context, buffer, (uint)buffer.Length, out _);
        if (readResult != (int)NexoraResult.Ok)
            return null;

        int length = Array.IndexOf(buffer, (byte)0);
        if (length < 0)
            length = buffer.Length;
        string text = Encoding.UTF8.GetString(buffer, 0, length).Trim();
        return text.Length > 0 ? text : null;
    }

    private void CleanupOnConstructionFailure()
    {
        _workQueue.CompleteAdding();
        if (_ownerThread is { IsAlive: true })
            _ownerThread.Join();
        _workQueue.Dispose();
        _initialized.Dispose();
        if (_library != IntPtr.Zero)
            NativeLibrary.Free(_library);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _workQueue.CompleteAdding();
        if (_ownerThread.IsAlive && Thread.CurrentThread != _ownerThread)
            _ownerThread.Join();

        _workQueue.Dispose();
        _initialized.Dispose();
        if (_oemLibrary != IntPtr.Zero)
        {
            NativeLibrary.Free(_oemLibrary);
            _oemLibrary = IntPtr.Zero;
        }
        NativeLibrary.Free(_library);
    }
}
