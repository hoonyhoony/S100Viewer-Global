using System.Runtime.InteropServices;

namespace S100Viewer.Global.NexoraInterop;

public sealed record NexoraRuntimeInfo(string Version, uint AbiVersion);

public static class NexoraRuntime
{
    private const uint SupportedAbiVersion = 1;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GetAbiVersion();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetVersion();

    public static NexoraRuntimeInfo Inspect(string libraryPath)
    {
        if (!Path.IsPathFullyQualified(libraryPath))
            throw new ArgumentException("NEXORA.dll의 절대 경로를 지정하세요.", nameof(libraryPath));

        IntPtr library = NativeLibrary.Load(
            libraryPath,
            typeof(NexoraRuntime).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.SafeDirectories);

        try
        {
            var getAbiVersion = Marshal.GetDelegateForFunctionPointer<GetAbiVersion>(
                NativeLibrary.GetExport(library, "nxGetAbiVersion"));
            uint abiVersion = getAbiVersion();
            if (abiVersion != SupportedAbiVersion)
                throw new InvalidOperationException($"지원 ABI는 {SupportedAbiVersion}이며 DLL의 ABI는 {abiVersion}입니다.");

            var getVersion = Marshal.GetDelegateForFunctionPointer<GetVersion>(
                NativeLibrary.GetExport(library, "nxGetVersion"));
            string version = Marshal.PtrToStringUTF8(getVersion())
                ?? throw new InvalidOperationException("NEXORA 버전 문자열을 읽지 못했습니다.");

            return new NexoraRuntimeInfo(version, abiVersion);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
