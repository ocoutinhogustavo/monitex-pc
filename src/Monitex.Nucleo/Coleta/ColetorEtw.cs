using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using Monitex.Nucleo.Nativo;

namespace Monitex.Nucleo.Coleta;

/// <summary>
/// Sessão ETW de kernel (DPC, ISR, E/S de disco). Requer admin.
/// Os eventos chegam numa thread própria; <see cref="Fechar"/> devolve o agregado do período.
/// Medido neste PC: ~6.800 eventos/s, ~0,2% de CPU, 0 eventos perdidos (28/11/2026).
/// </summary>
public sealed class ColetorEtw : IDisposable
{
    public const string NomeSessao = "Monitex-Kernel";

    private sealed class Acumulador
    {
        public double DpcMax; public ulong DpcRotina; public int Dpc1Ms;
        public double IsrMax; public ulong IsrRotina; public int Isr05Ms;
        public readonly Dictionary<int, (int N, double Soma, double Max)> Discos = new();
        public readonly Dictionary<int, (long L, long E, double Max)> Processos = new();
    }

    private readonly object _trava = new();
    private Acumulador _atual = new();
    private readonly MapaDrivers _drivers = new();
    private TraceEventSession? _sessao;
    private Thread? _thread;
    private DateTime _ultimaTentativa = DateTime.MinValue;

    public bool Disponivel => _sessao is not null && _thread is { IsAlive: true };
    public string? MotivoIndisponivel { get; private set; }

    public ColetorEtw() => Iniciar();

    private void Iniciar()
    {
        _ultimaTentativa = DateTime.UtcNow;
        if (!Environment.IsPrivilegedProcess) { MotivoIndisponivel = "requer administrador (rode como serviço ou elevado)"; return; }
        try
        {
            _drivers.AtualizarSeNecessario(TimeSpan.Zero);
            // Uma sessão com o mesmo nome (ex.: de uma execução anterior que caiu) é substituída.
            var s = new TraceEventSession(NomeSessao) { StopOnDispose = true, BufferSizeMB = 16 };
            s.EnableKernelProvider(KernelTraceEventParser.Keywords.DeferedProcedureCalls |
                                   KernelTraceEventParser.Keywords.Interrupt |
                                   KernelTraceEventParser.Keywords.DiskIO);
            var k = s.Source.Kernel;
            k.PerfInfoDPC += Dpc;
            k.PerfInfoTimerDPC += Dpc;
            k.PerfInfoISR += Isr;
            k.DiskIORead += d => Disco(d, leitura: true);
            k.DiskIOWrite += d => Disco(d, leitura: false);
            _sessao = s;
            _thread = new Thread(() => { try { s.Source.Process(); } catch { } })
                { IsBackground = true, Name = "Monitex-ETW", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            MotivoIndisponivel = null;
        }
        catch (Exception e)
        {
            MotivoIndisponivel = "falha ao iniciar sessão ETW: " + e.Message;
            _sessao?.Dispose(); _sessao = null;
        }
    }

    private void Dpc(DPCTraceData d)
    {
        double ms = d.ElapsedTimeMSec;
        lock (_trava)
        {
            if (ms > _atual.DpcMax) { _atual.DpcMax = ms; _atual.DpcRotina = d.Routine; }
            if (ms > 1) _atual.Dpc1Ms++;
        }
    }

    private void Isr(ISRTraceData d)
    {
        double ms = d.ElapsedTimeMSec;
        lock (_trava)
        {
            if (ms > _atual.IsrMax) { _atual.IsrMax = ms; _atual.IsrRotina = d.Routine; }
            if (ms > 0.5) _atual.Isr05Ms++;
        }
    }

    private void Disco(DiskIOTraceData d, bool leitura)
    {
        double ms = d.ElapsedTimeMSec;
        lock (_trava)
        {
            var x = _atual.Discos.GetValueOrDefault(d.DiskNumber);
            _atual.Discos[d.DiskNumber] = (x.N + 1, x.Soma + ms, Math.Max(x.Max, ms));
            var p = _atual.Processos.GetValueOrDefault(d.ProcessID);
            _atual.Processos[d.ProcessID] = leitura
                ? (p.L + d.TransferSize, p.E, Math.Max(p.Max, ms))
                : (p.L, p.E + d.TransferSize, Math.Max(p.Max, ms));
        }
    }

    /// <summary>Devolve o agregado desde a última chamada. Null se o ETW não estiver ativo.</summary>
    public AmostraEtw? Fechar()
    {
        if (!Disponivel)
        {
            if (_sessao is not null) { MotivoIndisponivel = "sessão ETW encerrada inesperadamente"; _sessao.Dispose(); _sessao = null; }
            if (Environment.IsPrivilegedProcess && DateTime.UtcNow - _ultimaTentativa > TimeSpan.FromSeconds(60)) Iniciar();
            return null;
        }

        Acumulador a;
        lock (_trava) { a = _atual; _atual = new Acumulador(); }
        _drivers.AtualizarSeNecessario(TimeSpan.FromMinutes(5)); // drivers carregados depois do início

        long perdidos = 0;
        try { perdidos = _sessao!.EventsLost; } catch { }

        return new AmostraEtw(
            a.DpcMax, a.DpcMax > 0 ? _drivers.Resolver(a.DpcRotina) : null, a.Dpc1Ms,
            a.IsrMax, a.IsrMax > 0 ? _drivers.Resolver(a.IsrRotina) : null, a.Isr05Ms,
            a.Discos.OrderBy(x => x.Key).Select(x => new LatenciaDiscoEtw(x.Key, x.Value.N, x.Value.Soma / x.Value.N, x.Value.Max)).ToList(),
            a.Processos.Select(x => new DiscoProcessoEtw(x.Key, x.Value.L, x.Value.E, x.Value.Max))
                       .OrderByDescending(x => x.BytesLidos + x.BytesEscritos).Take(20).ToList(),
            perdidos);
    }

    public void Dispose()
    {
        try { _sessao?.Dispose(); } catch { }
        _sessao = null;
    }
}
