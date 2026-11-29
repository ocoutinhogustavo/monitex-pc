using System.Runtime.InteropServices;

namespace Monitex.Nucleo.Coleta;

/// <summary>CPU, memória, discos, rede e contadores de GPU do Windows, numa única consulta PDH.</summary>
public sealed partial class ColetorSistema : IDisposable
{
    private readonly ConsultaPdh _pdh = new();

    public IReadOnlyList<string> Falhas => _pdh.Falhas;

    public ColetorSistema()
    {
        _pdh.Adicionar("cpu.util", @"\Processor Information(*)\% Processor Utility");
        _pdh.Adicionar("cpu.tempo", @"\Processor Information(*)\% Processor Time");
        _pdh.Adicionar("cpu.freq", @"\Processor Information(*)\Processor Frequency");
        _pdh.Adicionar("cpu.perf", @"\Processor Information(*)\% Processor Performance");
        _pdh.Adicionar("cpu.dpc", @"\Processor Information(_Total)\% DPC Time");
        _pdh.Adicionar("cpu.int", @"\Processor Information(_Total)\% Interrupt Time");
        _pdh.Adicionar("sis.fila", @"\System\Processor Queue Length");
        _pdh.Adicionar("sis.trocas", @"\System\Context Switches/sec");

        _pdh.Adicionar("mem.commit", @"\Memory\Committed Bytes");
        _pdh.Adicionar("mem.limite", @"\Memory\Commit Limit");
        _pdh.Adicionar("mem.paginas", @"\Memory\Pages Input/sec");

        _pdh.Adicionar("disco.ocioso", @"\PhysicalDisk(*)\% Idle Time");
        _pdh.Adicionar("disco.leitura", @"\PhysicalDisk(*)\Disk Read Bytes/sec");
        _pdh.Adicionar("disco.escrita", @"\PhysicalDisk(*)\Disk Write Bytes/sec");
        _pdh.Adicionar("disco.latL", @"\PhysicalDisk(*)\Avg. Disk sec/Read");
        _pdh.Adicionar("disco.latE", @"\PhysicalDisk(*)\Avg. Disk sec/Write");
        _pdh.Adicionar("disco.fila", @"\PhysicalDisk(*)\Current Disk Queue Length");

        _pdh.Adicionar("rede.rx", @"\Network Interface(*)\Bytes Received/sec");
        _pdh.Adicionar("rede.tx", @"\Network Interface(*)\Bytes Sent/sec");
        _pdh.Adicionar("rede.banda", @"\Network Interface(*)\Current Bandwidth");

        _pdh.Adicionar("gpu.motor", @"\GPU Engine(*)\Utilization Percentage");
        _pdh.Adicionar("gpu.dedicada", @"\GPU Adapter Memory(*)\Dedicated Usage");

        // Primeira coleta: base para os contadores de taxa.
        _pdh.Coletar();
    }

    public void Coletar() => _pdh.Coletar();

    public AmostraCpu LerCpu()
    {
        var util = PorNucleo(_pdh.Ler("cpu.util"));
        var perf = PorNucleo(_pdh.Ler("cpu.perf"));
        var freq = PorNucleo(_pdh.Ler("cpu.freq"));

        double[] freqNucleo = new double[util.Length];
        for (int i = 0; i < freqNucleo.Length && i < perf.Length && i < freq.Length; i++)
            freqNucleo[i] = freq[i] * perf[i] / 100.0;

        double? freqTotal = null;
        var fBase = _pdh.LerUnico("cpu.freq", "_Total");
        var fPerf = _pdh.LerUnico("cpu.perf", "_Total");
        if (fBase is not null && fPerf is not null) freqTotal = fBase.Value * fPerf.Value / 100.0;

        return new AmostraCpu(
            UsoTotalPct: Math.Min(100, _pdh.LerUnico("cpu.util", "_Total") ?? 0),
            TempoTotalPct: _pdh.LerUnico("cpu.tempo", "_Total") ?? 0,
            UsoPorNucleoPct: util.Select(v => Math.Min(100, v)).ToArray(),
            FrequenciaMHz: freqTotal,
            FrequenciaPorNucleoMHz: freqNucleo,
            DpcPct: _pdh.LerUnico("cpu.dpc") ?? 0,
            InterrupcaoPct: _pdh.LerUnico("cpu.int") ?? 0,
            FilaProcessador: _pdh.LerUnico("sis.fila") ?? 0,
            TrocasContextoSeg: _pdh.LerUnico("sis.trocas") ?? 0);
    }

    public AmostraMemoria LerMemoria()
    {
        var status = new MemoryStatusEx { Tamanho = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        GlobalMemoryStatusEx(ref status);
        const double MB = 1024 * 1024;
        return new AmostraMemoria(
            TotalMB: status.TotalFisica / MB,
            DisponivelMB: status.DisponivelFisica / MB,
            CommitMB: (_pdh.LerUnico("mem.commit") ?? 0) / MB,
            LimiteCommitMB: (_pdh.LerUnico("mem.limite") ?? 0) / MB,
            PaginasEntradaSeg: _pdh.LerUnico("mem.paginas") ?? 0);
    }

    public List<AmostraDisco> LerDiscos()
    {
        var ocioso = _pdh.Ler("disco.ocioso").Where(x => x.Instancia != "_Total").ToDictionary(x => x.Instancia, x => x.Valor);
        var leitura = Dic("disco.leitura");
        var escrita = Dic("disco.escrita");
        var latL = Dic("disco.latL");
        var latE = Dic("disco.latE");
        var fila = Dic("disco.fila");
        return ocioso.Keys.OrderBy(k => k).Select(k => new AmostraDisco(
            Nome: k,
            AtivoPct: Math.Clamp(100 - ocioso[k], 0, 100),
            LeituraBs: leitura.GetValueOrDefault(k),
            EscritaBs: escrita.GetValueOrDefault(k),
            LatenciaLeituraMs: latL.GetValueOrDefault(k) * 1000,
            LatenciaEscritaMs: latE.GetValueOrDefault(k) * 1000,
            Fila: fila.GetValueOrDefault(k))).ToList();
    }

    public List<AmostraRede> LerRedes()
    {
        var rx = Dic("rede.rx");
        var tx = Dic("rede.tx");
        var banda = Dic("rede.banda");
        return rx.Keys.OrderBy(k => k).Select(k => new AmostraRede(
            k, rx[k], tx.GetValueOrDefault(k), banda.GetValueOrDefault(k))).ToList();
    }

    /// <summary>
    /// Soma a utilização dos motores por tipo (3D, Copy, VideoDecode...). O Gerenciador de
    /// Tarefas mostra como "GPU" o maior desses totais.
    /// </summary>
    public (double? Motor3d, double? MotorMaximo, double? DedicadaMB) LerGpuWindows()
    {
        var motores = _pdh.Ler("gpu.motor");
        double? motor3d = null, maximo = null;
        if (motores.Count > 0)
        {
            var porTipo = new Dictionary<string, double>();
            foreach (var (inst, valor) in motores)
            {
                int i = inst.IndexOf("engtype_", StringComparison.Ordinal);
                string tipo = i >= 0 ? inst[(i + 8)..] : "?";
                porTipo[tipo] = porTipo.GetValueOrDefault(tipo) + valor;
            }
            motor3d = Math.Min(100, porTipo.GetValueOrDefault("3D"));
            maximo = Math.Min(100, porTipo.Values.Max());
        }
        var dedicada = _pdh.Ler("gpu.dedicada");
        double? dedicadaMB = dedicada.Count > 0 ? dedicada.Max(x => x.Valor) / (1024 * 1024) : null;
        return (motor3d, maximo, dedicadaMB);
    }

    private Dictionary<string, double> Dic(string chave) =>
        _pdh.Ler(chave).Where(x => x.Instancia != "_Total").GroupBy(x => x.Instancia).ToDictionary(g => g.Key, g => g.First().Valor);

    /// <summary>Instâncias "0,0".."0,11" ordenadas pelo índice do processador lógico.</summary>
    private static double[] PorNucleo(List<(string Instancia, double Valor)> itens) =>
        itens.Where(x => !x.Instancia.Contains("_Total"))
             .Select(x => (Idx: IndiceNucleo(x.Instancia), x.Valor))
             .Where(x => x.Idx >= 0)
             .OrderBy(x => x.Idx)
             .Select(x => x.Valor)
             .ToArray();

    private static int IndiceNucleo(string instancia)
    {
        // Formato "grupo,índice". Com 12 lógicos há um único grupo (0).
        var partes = instancia.Split(',');
        return partes.Length == 2 && int.TryParse(partes[0], out int g) && int.TryParse(partes[1], out int n) ? g * 64 + n : -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Tamanho;
        public uint CargaMemoria;
        public ulong TotalFisica;
        public ulong DisponivelFisica;
        public ulong TotalPaginacao;
        public ulong DisponivelPaginacao;
        public ulong TotalVirtual;
        public ulong DisponivelVirtual;
        public ulong DisponivelVirtualEstendida;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    public void Dispose() => _pdh.Dispose();
}
