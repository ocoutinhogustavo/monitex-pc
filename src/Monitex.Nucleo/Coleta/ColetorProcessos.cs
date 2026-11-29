using System.Diagnostics;
using System.Runtime.InteropServices;
using Monitex.Nucleo.Nativo;
using static Monitex.Nucleo.Nativo.NtDll;

namespace Monitex.Nucleo.Coleta;

/// <summary>
/// Instantâneo de todos os processos via NtQuerySystemInformation. Taxas (CPU %, E/S/s,
/// falhas/s) são calculadas pela diferença entre duas leituras consecutivas.
/// </summary>
public sealed class ColetorProcessos : IDisposable
{
    private readonly record struct Bruto(
        int Pid, long CriadoEm, string Nome, long Cpu100ns, long MemPrivada, long WorkingSet,
        long CommitPrivado, long LidoBytes, long EscritoBytes, uint FalhasDuras, int Threads, int Handles);

    private nint _buffer;
    private int _tamanho = 1024 * 1024;
    private Dictionary<(int, long), Bruto> _anterior = new();
    private long _ticksAnterior;
    private readonly int _processadores = Environment.ProcessorCount;

    public ColetorProcessos()
    {
        _buffer = Marshal.AllocHGlobal(_tamanho);
        (_anterior, _ticksAnterior) = (Indexar(LerBrutos()), Stopwatch.GetTimestamp());
    }

    /// <summary>Retorna todos os processos com taxas desde a última chamada.</summary>
    public List<AmostraProcesso> Coletar()
    {
        var atual = LerBrutos();
        long agora = Stopwatch.GetTimestamp();
        double segundos = (agora - _ticksAnterior) / (double)Stopwatch.Frequency;
        const double MB = 1024 * 1024;

        var saida = new List<AmostraProcesso>(atual.Count);
        foreach (var p in atual)
        {
            if (p.Pid == 0) continue; // "System Idle Process": seu "uso" é a CPU ociosa
            double cpu = 0, lido = 0, escrito = 0, falhas = 0;
            if (_anterior.TryGetValue((p.Pid, p.CriadoEm), out var a) && segundos > 0)
            {
                cpu = Math.Max(0, p.Cpu100ns - a.Cpu100ns) / (segundos * 1e7 * _processadores) * 100;
                lido = Math.Max(0, p.LidoBytes - a.LidoBytes) / segundos;
                escrito = Math.Max(0, p.EscritoBytes - a.EscritoBytes) / segundos;
                falhas = Math.Max(0, (long)p.FalhasDuras - a.FalhasDuras) / segundos;
            }
            saida.Add(new AmostraProcesso(p.Pid, p.Nome, cpu, p.MemPrivada / MB, p.WorkingSet / MB,
                p.CommitPrivado / MB, lido, escrito, falhas, p.Threads, p.Handles));
        }

        _anterior = Indexar(atual);
        _ticksAnterior = agora;
        return saida;
    }

    private static Dictionary<(int, long), Bruto> Indexar(List<Bruto> lista)
    {
        var d = new Dictionary<(int, long), Bruto>(lista.Count);
        foreach (var p in lista) d[(p.Pid, p.CriadoEm)] = p; // PID + horário de criação: evita confundir PID reutilizado
        return d;
    }

    private List<Bruto> LerBrutos()
    {
        while (true)
        {
            uint st = NtQuerySystemInformation(SystemProcessInformation, _buffer, (uint)_tamanho, out uint necessario);
            if (st == STATUS_INFO_LENGTH_MISMATCH)
            {
                Marshal.FreeHGlobal(_buffer);
                _tamanho = (int)Math.Max(necessario + 256 * 1024, _tamanho * 2L);
                _buffer = Marshal.AllocHGlobal(_tamanho);
                continue;
            }
            if (st != 0) throw new InvalidOperationException($"NtQuerySystemInformation falhou: 0x{st:X8}");
            break;
        }

        var lista = new List<Bruto>(400);
        int deslocamento = 0;
        while (true)
        {
            nint e = _buffer + deslocamento;
            int pid = (int)Marshal.ReadIntPtr(e, Spi.UniqueProcessId);
            int tamNome = (ushort)Marshal.ReadInt16(e, Spi.ImageNameLength);
            nint ptrNome = Marshal.ReadIntPtr(e, Spi.ImageNameBuffer);
            string nome = ptrNome != 0 && tamNome > 0 ? Marshal.PtrToStringUni(ptrNome, tamNome / 2) : (pid == 0 ? "Idle" : "?");

            lista.Add(new Bruto(
                Pid: pid,
                CriadoEm: Marshal.ReadInt64(e, Spi.CreateTime),
                Nome: nome,
                Cpu100ns: Marshal.ReadInt64(e, Spi.UserTime) + Marshal.ReadInt64(e, Spi.KernelTime),
                MemPrivada: Marshal.ReadInt64(e, Spi.WorkingSetPrivateSize),
                WorkingSet: (long)Marshal.ReadIntPtr(e, Spi.WorkingSetSize),
                CommitPrivado: (long)Marshal.ReadIntPtr(e, Spi.PrivatePageCount),
                LidoBytes: Marshal.ReadInt64(e, Spi.ReadTransferCount),
                EscritoBytes: Marshal.ReadInt64(e, Spi.WriteTransferCount),
                FalhasDuras: (uint)Marshal.ReadInt32(e, Spi.HardFaultCount),
                Threads: Marshal.ReadInt32(e, Spi.NumberOfThreads),
                Handles: Marshal.ReadInt32(e, Spi.HandleCount)));

            int proximo = Marshal.ReadInt32(e, Spi.NextEntryOffset);
            if (proximo == 0) break;
            deslocamento += proximo;
        }
        return lista;
    }

    public void Dispose()
    {
        if (_buffer != 0) Marshal.FreeHGlobal(_buffer);
        _buffer = 0;
    }
}
