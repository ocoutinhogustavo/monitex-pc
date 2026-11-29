using System.Runtime.InteropServices;

namespace Monitex.Nucleo.Nativo;

/// <summary>Lê a linha de comando de um processo (NtQueryInformationProcess, classe 60, Windows 8.1+).</summary>
public static partial class LinhaComando
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;

    public static string? Ler(int pid)
    {
        nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        nint buf = 0;
        try
        {
            uint tamanho = 4096;
            for (int tentativa = 0; tentativa < 3; tentativa++)
            {
                buf = Marshal.AllocHGlobal((int)tamanho);
                uint st = NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, tamanho, out uint necessario);
                if (st == 0)
                {
                    // O buffer começa com UNICODE_STRING (Length, MaximumLength, pad, Buffer).
                    int len = (ushort)Marshal.ReadInt16(buf, 0);
                    nint ptr = Marshal.ReadIntPtr(buf, 8);
                    return ptr == 0 || len == 0 ? "" : Marshal.PtrToStringUni(ptr, len / 2);
                }
                Marshal.FreeHGlobal(buf); buf = 0;
                if (st != STATUS_INFO_LENGTH_MISMATCH) return null;
                tamanho = Math.Max(necessario, tamanho * 2);
            }
            return null;
        }
        finally
        {
            if (buf != 0) Marshal.FreeHGlobal(buf);
            CloseHandle(h);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);

    [LibraryImport("ntdll.dll")]
    private static partial uint NtQueryInformationProcess(nint process, int infoClass, nint info, uint length, out uint returnLength);
}
