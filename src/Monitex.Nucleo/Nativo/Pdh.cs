using System.Runtime.InteropServices;

namespace Monitex.Nucleo.Nativo;

/// <summary>
/// P/Invoke mínimo da Performance Data Helper (pdh.dll), a API dos contadores de
/// desempenho do Windows (a mesma usada pelo Monitor de Desempenho e pelo Get-Counter).
/// </summary>
public static partial class Pdh
{
    public const uint ERROR_SUCCESS = 0;
    public const uint PDH_MORE_DATA = 0x800007D2;
    public const uint PDH_CSTATUS_VALID_DATA = 0x0;
    public const uint PDH_CSTATUS_NEW_DATA = 0x1;
    public const uint PDH_FMT_DOUBLE = 0x00000200;
    public const uint PDH_FMT_NOCAP100 = 0x00008000;

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    // Usa o nome em INGLÊS do contador: funciona em qualquer idioma do Windows.
    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhAddEnglishCounter(nint query, string fullCounterPath, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    public static partial uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint bufferSize, out uint itemCount, nint itemBuffer);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCloseQuery(nint query);

    /// <summary>PDH_FMT_COUNTERVALUE_ITEM_W com valor double (x64: 24 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ItemValor
    {
        public nint Nome;      // LPWSTR szName
        public uint CStatus;   // PDH_FMT_COUNTERVALUE.CStatus
        public double Valor;   // união: doubleValue (alinhado em 8 -> offset 16)
    }
}
