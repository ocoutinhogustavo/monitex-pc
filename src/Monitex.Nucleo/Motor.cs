using System.Diagnostics;
using Monitex.Nucleo.Analise;
using Monitex.Nucleo.Armazenamento;
using Monitex.Nucleo.Coleta;

namespace Monitex.Nucleo;

public sealed record ConfigMotor(
    string PastaDados,
    OpcoesColetor? Coleta = null,
    LimiaresDeteccao? Limiares = null,
    PoliticaRetencao? Retencao = null,
    int SegundosAntes = 60,
    int SegundosDepois = 30,
    int ProcessosGravados = 15,
    int IntervaloProcessosSegundos = 5,
    string Atalho = "Ctrl+Alt+F12");

public sealed record ConsumoProprio(double CpuPct, double MemoriaPrivadaMB, int Threads, double ColetaMs, long AmostrasAtrasadas);

/// <summary>
/// Laço principal: coleta 1 amostra/s, mantém um buffer dos últimos minutos em memória,
/// detecta eventos, monta a janela antes/durante/depois, diagnostica e grava.
/// </summary>
public sealed class Motor : IDisposable
{
    private const int TamanhoBuffer = 300; // 5 min de amostras completas em memória

    private readonly ConfigMotor _cfg;
    private readonly Coletor _coletor;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _parar = new();
    private readonly object _trava = new();
    private readonly LinkedList<Amostra> _buffer = new();
    private readonly List<EventoDetectado> _pendentes = new();       // sintomas aguardando o "depois"
    private readonly List<EventoDetectado> _condicoesRecentes = new(); // para cruzar com sintomas
    private readonly Queue<(DateTime Minuto, Dictionary<string, double> Medias, bool ComEvento)> _minutos = new();
    private readonly List<Dictionary<string, double?>> _minutoAtual = new();
    private DateTime _minutoCorrente = DateTime.MinValue;
    private bool _eventoNoMinuto;
    private DateTime _ultimosProcessos = DateTime.MinValue;
    private DateTime _ultimaRetencao = DateTime.MinValue;
    private long _atrasadas;
    private long _amostrasGravadas;
    private readonly int _meuPid = Environment.ProcessId;

    public ConfigMotor Config => _cfg;
    public Banco Banco { get; }
    public Detector Detector { get; }
    public DateTime IniciadoEm { get; } = DateTime.Now;
    public Amostra? Ultima { get; private set; }
    public ConsumoProprio? Consumo { get; private set; }
    public IReadOnlyList<EstadoFonte> Fontes => _coletor.Fontes();

    public Motor(ConfigMotor cfg)
    {
        _cfg = cfg;
        Directory.CreateDirectory(cfg.PastaDados);
        Banco = new Banco(Path.Combine(cfg.PastaDados, "monitex.db"));
        Detector = new Detector(cfg.Limiares);
        _coletor = new Coletor(cfg.Coleta ?? new OpcoesColetor());
        foreach (var f in _coletor.Fontes()) Log.Info($"fonte {f.Nome}: {(f.Ativa ? "ativa" : "INATIVA")} {f.Observacao}");
        _thread = new Thread(Laco) { IsBackground = true, Name = "Monitex-Coleta", Priority = ThreadPriority.AboveNormal };
    }

    public void Iniciar() => _thread.Start();

    public List<EventoDetectado> EventosAbertos()
    {
        lock (_trava) return [.. Detector.Abertos, .. _pendentes];
    }

    public List<Amostra> Recentes(int segundos)
    {
        lock (_trava)
        {
            var limite = DateTime.Now.AddSeconds(-segundos);
            return _buffer.Where(a => a.Instante >= limite).ToList();
        }
    }

    private void Laco()
    {
        var relogio = Stopwatch.StartNew();
        long proximo = 1000;
        while (!_parar.IsSet)
        {
            long espera = proximo - relogio.ElapsedMilliseconds;
            if (espera > 0 && _parar.Wait((int)espera)) break;
            if (relogio.ElapsedMilliseconds - proximo > 2000)
            {
                // Ficamos >2 s atrasados (o próprio sistema congelou?): retoma o ritmo sem tentar recuperar.
                _atrasadas++;
                proximo = relogio.ElapsedMilliseconds;
            }
            proximo += 1000;
            try { Processar(_coletor.Coletar()); }
            catch (Exception e) { Log.Erro("falha no ciclo de coleta", e); }
        }
    }

    /// <summary>Processa uma amostra. Público para testes (injeção de amostras sintéticas).</summary>
    public void Processar(Amostra a)
    {
        List<EventoDetectado> fechados;
        lock (_trava)
        {
            Ultima = a;
            _buffer.AddLast(a);
            while (_buffer.Count > TamanhoBuffer) _buffer.RemoveFirst();
            fechados = Detector.Avaliar(a);
            if (Detector.Abertos.Any() || fechados.Count > 0) _eventoNoMinuto = true;
        }

        if (a.Processos.FirstOrDefault(p => p.Pid == _meuPid) is { } eu)
            Consumo = new ConsumoProprio(eu.CpuPct, eu.MemoriaPrivadaMB, eu.Threads, a.DuracaoColetaMs, _atrasadas);

        Banco.GravarAmostra(a, comDetalhe: _amostrasGravadas++ % 5 == 0);
        GravarProcessosSeDevido(a.Instante);
        AcumularMinuto(a);

        foreach (var e in fechados)
        {
            Log.Info($"evento: {e.Titulo} {e.Inicio:HH:mm:ss}-{e.Fim:HH:mm:ss} {e.Descricao}");
            if (e.Categoria == CategoriaEvento.Condicao)
            {
                Banco.GravarEvento(e, null, null);
                lock (_trava) _condicoesRecentes.Add(e);
            }
            else lock (_trava) _pendentes.Add(e);
        }

        FinalizarPendentes(a.Instante, forcar: false);

        if (a.Instante - _ultimaRetencao > TimeSpan.FromHours(1))
        {
            _ultimaRetencao = a.Instante;
            Banco.AplicarRetencao(a.Instante, _cfg.Retencao ?? new PoliticaRetencao());
        }
    }

    private void FinalizarPendentes(DateTime agora, bool forcar)
    {
        List<EventoDetectado> prontos;
        List<Amostra> buffer;
        List<EventoDetectado> condicoes;
        lock (_trava)
        {
            prontos = _pendentes.Where(e => forcar || agora >= (e.Fim ?? e.Inicio).AddSeconds(_cfg.SegundosDepois)).ToList();
            if (prontos.Count == 0) return;
            _pendentes.RemoveAll(prontos.Contains);
            buffer = [.. _buffer];
            _condicoesRecentes.RemoveAll(c => (c.Fim ?? agora) < agora.AddMinutes(-30));
            condicoes = [.. _condicoesRecentes, .. Detector.Abertos.Where(x => x.Categoria == CategoriaEvento.Condicao)];
        }

        var normal = LinhaDeBase();
        foreach (var e in prontos)
        {
            var ini = e.Inicio.AddSeconds(-_cfg.SegundosAntes - 15);
            var fim = (e.Fim ?? e.Inicio).AddSeconds(_cfg.SegundosDepois);
            var janela = buffer.Where(x => x.Instante >= ini && x.Instante <= fim).ToList();
            var sobrepostas = condicoes.Where(c => c.Inicio <= fim && (c.Fim ?? agora) >= ini).ToList();
            try
            {
                var d = MotorDiagnostico.Diagnosticar(e, janela, normal, sobrepostas, _cfg.Limiares?.CpuTemperaturaC ?? 90);
                if (buffer.Count > 0 && buffer[0].Instante > ini)
                    d = d with { Limitacoes = [.. d.Limitacoes, buffer.Count >= TamanhoBuffer
                        ? "O evento é mais longo que o buffer em memória (5 min); a janela foi truncada."
                        : $"O monitor iniciou às {buffer[0].Instante:HH:mm:ss}; não há dados de antes disso."] };
                Banco.GravarEvento(e, d, janela);
                Log.Info($"diagnóstico: {d.Resumo}");
            }
            catch (Exception ex) { Log.Erro("falha ao diagnosticar evento", ex); Banco.GravarEvento(e, null, janela); }
        }
    }

    private void GravarProcessosSeDevido(DateTime agora)
    {
        if ((agora - _ultimosProcessos).TotalSeconds < _cfg.IntervaloProcessosSegundos) return;
        _ultimosProcessos = agora;
        List<Amostra> ultimas;
        lock (_trava) ultimas = _buffer.Reverse().Take(_cfg.IntervaloProcessosSegundos).ToList();
        if (ultimas.Count == 0) return;

        // Média do intervalo por processo (pid + nome evita confundir PID reaproveitado).
        var medias = ultimas.SelectMany(a => a.Processos).GroupBy(p => (p.Pid, p.Nome)).Select(g =>
        {
            int n = ultimas.Count;
            var f = g.First();
            return new ProcessoCompacto(f.Pid, f.Nome, f.Tipo, Math.Round(g.Sum(p => p.CpuPct) / n, 2), Math.Round(g.Max(p => p.MemoriaPrivadaMB), 1),
                Math.Round(g.Sum(p => p.LeituraEsBs) / n), Math.Round(g.Sum(p => p.EscritaEsBs) / n), Math.Round(g.Sum(p => p.FalhasDurasSeg) / n));
        }).ToList();

        int cota = Math.Max(1, _cfg.ProcessosGravados / 3);
        var escolhidos = medias.OrderByDescending(p => p.Cpu).Take(cota)
            .Concat(medias.OrderByDescending(p => p.Mem).Take(cota))
            .Concat(medias.OrderByDescending(p => p.EsL + p.EsE).Take(cota))
            .Concat(medias.OrderByDescending(p => p.Cpu))
            .DistinctBy(p => (p.Pid, p.Nome)).Take(_cfg.ProcessosGravados).ToList();
        Banco.GravarProcessos(agora, escolhidos);
    }

    private void AcumularMinuto(Amostra a)
    {
        var minuto = new DateTime(a.Instante.Year, a.Instante.Month, a.Instante.Day, a.Instante.Hour, a.Instante.Minute, 0, a.Instante.Kind);
        if (minuto != _minutoCorrente && _minutoAtual.Count > 0)
        {
            Banco.GravarResumoMinuto(_minutoCorrente, _minutoAtual);
            var medias = Metricas.Todas.Select(m => (m.Chave, V: _minutoAtual.Select(x => x[m.Chave]).OfType<double>().ToList()))
                .Where(x => x.V.Count > 0).ToDictionary(x => x.Chave, x => x.V.Average());
            lock (_trava)
            {
                _minutos.Enqueue((_minutoCorrente, medias, _eventoNoMinuto));
                while (_minutos.Count > 60) _minutos.Dequeue();
            }
            _minutoAtual.Clear();
            _eventoNoMinuto = false;
        }
        _minutoCorrente = minuto;
        _minutoAtual.Add(Metricas.Extrair(a));
    }

    /// <summary>Linha de base: mediana das médias por minuto da última hora, ignorando minutos com eventos.</summary>
    public Dictionary<string, double> LinhaDeBase()
    {
        List<Dictionary<string, double>> minutos;
        lock (_trava) minutos = _minutos.Where(m => !m.ComEvento).Select(m => m.Medias).ToList();
        var r = new Dictionary<string, double>();
        if (minutos.Count < 3) return r; // pouco histórico: melhor não afirmar o que é "normal"
        foreach (var m in Metricas.Todas)
        {
            var v = minutos.Where(x => x.ContainsKey(m.Chave)).Select(x => x[m.Chave]).OrderBy(x => x).ToList();
            if (v.Count > 0) r[m.Chave] = v[v.Count / 2];
        }
        return r;
    }

    public void Dispose()
    {
        _parar.Set();
        if (_thread.IsAlive) _thread.Join(TimeSpan.FromSeconds(10));
        try { FinalizarPendentes(DateTime.Now, forcar: true); } catch (Exception e) { Log.Erro("finalizar pendentes", e); }
        if (_minutoAtual.Count > 0) Banco.GravarResumoMinuto(_minutoCorrente, _minutoAtual);
        _coletor.Dispose();
        Banco.Dispose();
    }
}
