using System.Runtime.InteropServices;

namespace Monitex.Nucleo.Nativo;

/// <summary>
/// P/Invoke mínimo da NVIDIA Management Library (nvml.dll, instalada pelo driver em System32).
/// É a mesma biblioteca que o nvidia-smi usa.
/// </summary>
public static partial class Nvml
{
    private const string Lib = "nvml.dll";

    public const int SUCCESS = 0;
    public const int ERROR_NOT_SUPPORTED = 3;

    public const int TEMPERATURE_GPU = 0;
    public const int CLOCK_GRAPHICS = 0;
    public const int CLOCK_MEM = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct Utilizacao
    {
        public uint Gpu;     // % do tempo em que algum kernel executou na GPU
        public uint Memoria; // % do tempo em que a MEMÓRIA foi lida/escrita (NÃO é ocupação da VRAM)
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InfoMemoria
    {
        public ulong Total;
        public ulong Livre;
        public ulong Usada;
    }

    /// <summary>nvmlMemory_v2_t: separa a memória reservada pelo driver da realmente usada.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct InfoMemoriaV2
    {
        public uint Versao;      // NVML_STRUCT_VERSION(Memory, 2) = sizeof | (2 << 24)
        public ulong Total;
        public ulong Reservada;
        public ulong Livre;
        public ulong Usada;
    }

    public static uint VersaoInfoMemoriaV2 => (uint)Marshal.SizeOf<InfoMemoriaV2>() | (2u << 24);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetMemoryInfo_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetMemoryInfoV2(nint device, ref InfoMemoriaV2 memory);

    [LibraryImport(Lib, EntryPoint = "nvmlInit_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int Init();

    [LibraryImport(Lib, EntryPoint = "nvmlShutdown")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int Shutdown();

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetCount_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetCount(out uint count);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetHandleByIndex(uint index, out nint device);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetName")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetName(nint device, [Out] byte[] name, uint length);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetTemperature")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetTemperature(nint device, int sensor, out uint temp);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetUtilizationRates")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetUtilizationRates(nint device, out Utilizacao utilization);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetMemoryInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetMemoryInfo(nint device, out InfoMemoria memory);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetClockInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetClockInfo(nint device, int type, out uint clockMHz);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetFanSpeed")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetFanSpeed(nint device, out uint speed);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetPowerUsage")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetPowerUsage(nint device, out uint milliwatts);

    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetPerformanceState")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetPerformanceState(nint device, out int pState);

    // Nome antigo, ainda exportado; o novo é nvmlDeviceGetCurrentClocksEventReasons.
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int DeviceGetCurrentClocksThrottleReasons(nint device, out ulong reasons);

    /// <summary>Traduz a máscara de motivos de redução de clock (nvml.h).</summary>
    public static IReadOnlyList<string> DecodificarMotivosReducao(ulong m)
    {
        var r = new List<string>();
        if ((m & 0x1) != 0) r.Add("ociosa");
        if ((m & 0x2) != 0) r.Add("clock-aplicacao");
        if ((m & 0x4) != 0) r.Add("limite-energia-sw");
        if ((m & 0x8) != 0) r.Add("reducao-hw");
        if ((m & 0x10) != 0) r.Add("sync-boost");
        if ((m & 0x20) != 0) r.Add("termico-sw");
        if ((m & 0x40) != 0) r.Add("termico-hw");
        if ((m & 0x80) != 0) r.Add("freio-energia-hw");
        if ((m & 0x100) != 0) r.Add("clock-display");
        return r;
    }
}
