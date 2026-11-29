using System.Runtime.InteropServices;

namespace Monitex.Nucleo.Nativo;

/// <summary>
/// NtQuerySystemInformation(SystemProcessInformation): devolve TODOS os processos numa
/// única chamada, sem abrir handle de cada um (funciona sem admin, inclusive para
/// processos protegidos). É a mesma fonte usada por Process Hacker / System Informer.
/// </summary>
public static partial class NtDll
{
    public const int SystemProcessInformation = 5;
    public const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;

    [LibraryImport("ntdll.dll")]
    public static partial uint NtQuerySystemInformation(int systemInformationClass, nint buffer, uint length, out uint returnLength);

    /// <summary>
    /// Offsets (x64) da estrutura SYSTEM_PROCESS_INFORMATION, conforme os cabeçalhos phnt
    /// (System Informer). Validados empiricamente comparando com Get-Process (ver docs).
    /// </summary>
    public static class Spi
    {
        public const int NextEntryOffset = 0;        // ULONG
        public const int NumberOfThreads = 4;        // ULONG
        public const int WorkingSetPrivateSize = 8;  // LARGE_INTEGER (bytes) = coluna "Memória" do Gerenciador
        public const int HardFaultCount = 16;        // ULONG (acumulado)
        public const int CreateTime = 32;            // LARGE_INTEGER (FILETIME)
        public const int UserTime = 40;              // LARGE_INTEGER (100 ns)
        public const int KernelTime = 48;            // LARGE_INTEGER (100 ns)
        public const int ImageNameLength = 56;       // UNICODE_STRING.Length (USHORT, bytes)
        public const int ImageNameBuffer = 64;       // UNICODE_STRING.Buffer (PWSTR)
        public const int UniqueProcessId = 80;       // HANDLE
        public const int HandleCount = 96;           // ULONG
        public const int SessionId = 100;            // ULONG
        public const int WorkingSetSize = 144;       // SIZE_T (bytes)
        public const int PrivatePageCount = 200;     // SIZE_T (bytes) = "commit" privado
        public const int ReadTransferCount = 232;    // LARGE_INTEGER (bytes, TODA E/S, não só disco)
        public const int WriteTransferCount = 240;   // LARGE_INTEGER
    }
}
