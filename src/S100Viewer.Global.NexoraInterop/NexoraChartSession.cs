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

public sealed record NexoraExchangeSceneResponse(
    bool HasCells,
    uint CandidateCellCount,
    uint SelectedCells,
    uint AppliedUpdates,
    uint ExcludedUnpermitted,
    string? RawObjectsJson,
    string? RawSceneInfoJson,
    string SdkVersion,
    uint AbiVersion);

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

    private readonly BlockingCollection<Action> _workQueue = new();
    private readonly Thread _ownerThread;
    private readonly ManualResetEventSlim _initialized = new(false);

    private Exception? _initError;
    private IntPtr _context;
    private IntPtr _oemLibrary;
    private string? _boundOemPath;
    private bool _hasOpenChart;
    private bool _disposed;

    public string LibraryPath { get; }
    public string SdkVersion { get; }
    public uint AbiVersion { get; }
    public NexoraCapabilities Capabilities { get; }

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

    public Task<NexoraExchangeSceneResponse> LoadExchangeSceneAndQueryAsync(
        string featureCataloguePath,
        string portrayalCataloguePath,
        string baseCataloguePath,
        string? updateCataloguePath,
        NxGeoBounds selectionBounds,
        NxGeoBounds queryBounds,
        uint maximumCells = 4,
        ProtectedExchangeOptions? protectedOptions = null,
        CancellationToken cancellationToken = default)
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

                uint candidateCount = CountCandidateCellsOnOwnerThread(baseCataloguePath, selectionBounds, maximumCells);
                if (candidateCount == 0)
                {
                    if (_hasOpenChart)
                    {
                        _ = _closeChart(_context);
                        _hasOpenChart = false;
                    }
                    tcs.SetResult(new NexoraExchangeSceneResponse(
                        HasCells: false,
                        CandidateCellCount: 0,
                        SelectedCells: 0,
                        AppliedUpdates: 0,
                        ExcludedUnpermitted: 0,
                        RawObjectsJson: null,
                        RawSceneInfoJson: null,
                        SdkVersion,
                        AbiVersion));
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();

                NxSceneReport report = LoadExchangeSceneOnOwnerThread(
                    featureCataloguePath, portrayalCataloguePath, baseCataloguePath, updateCataloguePath,
                    selectionBounds, maximumCells, protectedOptions);

                cancellationToken.ThrowIfCancellationRequested();

                string sceneInfoJson = QuerySceneInfoOnOwnerThread();
                string objectsJson = QueryLoadedChartObjectsOnOwnerThread(queryBounds);

                tcs.SetResult(new NexoraExchangeSceneResponse(
                    HasCells: true,
                    CandidateCellCount: candidateCount,
                    SelectedCells: report.SelectedCells,
                    AppliedUpdates: report.AppliedUpdates,
                    ExcludedUnpermitted: report.ExcludedUnpermitted,
                    RawObjectsJson: objectsJson,
                    RawSceneInfoJson: sceneInfoJson,
                    SdkVersion,
                    AbiVersion));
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

    private string QueryLoadedChartObjectsOnOwnerThread(NxGeoBounds bounds)
    {
        if (!Capabilities.HasFlag(NexoraCapabilities.S101ChartQuery))
            throw new InvalidOperationException("현재 NEXORA.dll이 NX_CAP_S101_CHART_QUERY 기능을 보고하지 않습니다.");

        return ReadUtf8QueryBuffer(
            "nxQueryLoadedChartObjects",
            (byte[]? buf, uint cap, out uint req) => _queryLoadedChartObjects(_context, in bounds, buf, cap, out req));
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
        ProtectedExchangeOptions? protectedOptions)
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
                PortrayalMode = 0, // 구조적 객체·측심점 조회용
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
