using System.Runtime.InteropServices;

namespace S100Viewer.Global.NexoraInterop;

public enum NexoraResult
{
    Ok = 0,
    InvalidArgument = 1,
    AbiMismatch = 2,
    OutOfMemory = 3,
    WrongThread = 4,
    Internal = 5,
    Unsupported = 6,
    Io = 7,
    Data = 8,
    Busy = 9,
    NotReady = 10,
    Portrayal = 11,
    Render = 12,
    NotFound = 13,
    Authorization = 14,
    BufferTooSmall = 15,
    SceneLimit = 16,
}

[Flags]
public enum NexoraCapabilities : ulong
{
    None = 0,
    S101BaseBgra = 1UL << 0,
    S101FeaturePick = 1UL << 1,
    S101SoundingQuery = 1UL << 2,
    S101LoadedRouteCheck = 1UL << 3,
    S101ExchangeRouteCheck = 1UL << 4,
    S101ChartQuery = 1UL << 5,
    S101NavigationRisk = 1UL << 6,
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct NxContextOptions
{
    public uint StructSize;
    public uint AbiVersion;
    public uint Flags;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct NxGeoBounds
{
    public uint StructSize;
    public uint Reserved;
    public double WestLongitudeDegrees;
    public double SouthLatitudeDegrees;
    public double EastLongitudeDegrees;
    public double NorthLatitudeDegrees;

    public static NxGeoBounds Create(double west, double south, double east, double north) => new()
    {
        StructSize = (uint)Marshal.SizeOf<NxGeoBounds>(),
        Reserved = 0,
        WestLongitudeDegrees = west,
        SouthLatitudeDegrees = south,
        EastLongitudeDegrees = east,
        NorthLatitudeDegrees = north,
    };
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct NxSoundingInfo
{
    public uint StructSize;
    public uint CellIndex;
    public uint MinimumDisplayScale;
    public uint Reserved;
    public double DepthMeters;
    public double DistanceMeters;
    public double LongitudeDegrees;
    public double LatitudeDegrees;
    public fixed byte DatasetId[96];
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct NxExchangeSceneOptions
{
    public uint StructSize;
    public uint Flags;
    public uint MaximumCells;
    public uint PortrayalMode;
    public uint Palette;
    public uint Reserved;
    public IntPtr FeatureCataloguePath;
    public IntPtr PortrayalCataloguePath;
    public IntPtr BaseCataloguePath;
    public IntPtr UpdateCataloguePath;
    public IntPtr PermitPath;
    public IntPtr PermitSignaturePath;
    public IntPtr CredentialCallback;
    public IntPtr CredentialUserData;
    public NxGeoBounds Bounds;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct NxSceneReport
{
    public uint StructSize;
    public uint SelectedCells;
    public uint AppliedUpdates;
    public uint ExcludedUnpermitted;
    public uint PortrayalFallbacks;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct NxS101CellInfo
{
    public uint StructSize;
    public uint EditionNumber;
    public uint UpdateNumber;
    public uint HasCoverage;
    public NxGeoBounds CoverageDegrees;
    public fixed byte DatasetId[96];
    public fixed byte RelativePath[260];
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct NxPart15OemOperations
{
    public uint StructSize;
    public uint Version;
    public IntPtr UserData;
    public IntPtr IssueUserPermit;
    public IntPtr UnwrapDatasetKey;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct NxPlanarCameraInfo
{
    public uint StructSize;
    public uint ProjectionType;
    public uint ViewportWidth;
    public uint ViewportHeight;
    public double CenterLongitudeDegrees;
    public double CenterLatitudeDegrees;
    public double ProjectedCenterX;
    public double ProjectedCenterY;
    public double GroundMetersPerPixel;
    public double ClockwiseRotationDegrees;
    public double ScaleFactorK;
    public uint Flags;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct NxPreparedCacheOptions
{
    public uint StructSize;
    public uint Enabled;
    public uint MaximumMebibytes;
    public uint Reserved;
    public IntPtr DirectoryPath;
}

internal static class NexoraNative
{
    internal const uint SupportedAbiVersion = 1;
    internal const uint ProtectedOpenRequireTrustedSignature = 1;
    internal const uint Part15OemOperationsVersion = 1;

    internal static void VerifyAbiLayout()
    {
        if (Marshal.SizeOf<NxContextOptions>() != 16)
            throw new InvalidOperationException("NxContextOptions ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxGeoBounds>() != 40)
            throw new InvalidOperationException("NxGeoBounds ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxSoundingInfo>() != 144)
            throw new InvalidOperationException("NxSoundingInfo ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxExchangeSceneOptions>() != 128)
            throw new InvalidOperationException("NxExchangeSceneOptions ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxSceneReport>() != 24)
            throw new InvalidOperationException("NxSceneReport ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxS101CellInfo>() != 416)
            throw new InvalidOperationException("NxS101CellInfo ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxPart15OemOperations>() != 32)
            throw new InvalidOperationException("NxPart15OemOperations ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxPlanarCameraInfo>() != 80)
            throw new InvalidOperationException("NxPlanarCameraInfo ABI 크기가 일치하지 않습니다.");
        if (Marshal.SizeOf<NxPreparedCacheOptions>() != 24)
            throw new InvalidOperationException("NxPreparedCacheOptions ABI 크기가 일치하지 않습니다.");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint NxGetAbiVersion();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr NxGetVersion();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr NxGetResultMessage(int result);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate ulong NxGetCapabilities();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxCreateContext(ref NxContextOptions options, out IntPtr outContext);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxDestroyContext(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGetLastError(IntPtr context, byte[]? output, uint outputCapacity, out uint requiredBytes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxOpenChart(IntPtr context, IntPtr fcPathUtf8, IntPtr pcPathUtf8, IntPtr chartPathUtf8);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxCloseChart(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxQueryLoadedChartObjects(
        IntPtr context,
        in NxGeoBounds bounds,
        byte[]? outputUtf8,
        uint outputCapacity,
        out uint requiredBytes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxFindNearestSounding(
        IntPtr context,
        double longitudeDegrees,
        double latitudeDegrees,
        double maximumDistanceMeters,
        ref NxSoundingInfo outInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSelectS101Cells(
        IntPtr context,
        IntPtr catalogueXmlPathUtf8,
        in NxGeoBounds viewDegrees,
        uint maximumCells,
        [In, Out] NxS101CellInfo[]? outCells,
        uint outputCapacity,
        out uint outCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxLoadExchangeScene(
        IntPtr context,
        in NxExchangeSceneOptions options,
        ref NxSceneReport report);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGetSceneInfo(
        IntPtr context,
        byte[]? outputUtf8,
        uint capacity,
        out uint requiredBytes);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSetPart15TrustRootPath(
        IntPtr context,
        IntPtr certificatePathUtf8);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSetPart15OemOperations(
        IntPtr context,
        in NxPart15OemOperations operations);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxPart15GetOemOperations(
        ref NxPart15OemOperations output);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSetDisplayMode(
        IntPtr context,
        uint mode);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSetViewBounds(
        IntPtr context,
        in NxGeoBounds bounds);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGetViewBounds(
        IntPtr context,
        ref NxGeoBounds outBounds);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxRenderChart(
        IntPtr context,
        uint width,
        uint height,
        uint stride,
        byte[] pixels,
        ulong bufferSize);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGetPlanarCamera(
        IntPtr context,
        ref NxPlanarCameraInfo outCamera);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxScreenToGeo(
        IntPtr context,
        double pixelX,
        double pixelY,
        out double outLongitudeDegrees,
        out double outLatitudeDegrees);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGeoToScreen(
        IntPtr context,
        double longitudeDegrees,
        double latitudeDegrees,
        out double outPixelX,
        out double outPixelY);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGetDisplayScale(
        IntPtr context,
        out double outScaleDenominator);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSetDisplayScale(
        IntPtr context,
        double scaleDenominator);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSetViewCenter(
        IntPtr context,
        double longitudeDegrees,
        double latitudeDegrees);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxSetPreparedCacheOptions(
        IntPtr context,
        in NxPreparedCacheOptions options);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxClearPreparedCache(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGetDisplayMode(
        IntPtr context,
        out uint outMode);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NxGetRenderBackend(
        IntPtr context,
        byte[] output,
        uint capacity);
}
