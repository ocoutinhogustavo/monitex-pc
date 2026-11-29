using Monitex.Nucleo.Coleta;

namespace Monitex.Nucleo.Analise;

/// <summary>Sintoma = algo que o usuário sente (travou). Condição = recurso sob pressão (possível causa).</summary>
public enum CategoriaEvento { Sintoma, Condicao }

public enum TipoEvento
{
    // Sintomas
    AtrasoSistema, ProgramaNaoRespondendo, MarcacaoManual,
    // Condições
    CpuSaturada, MemoriaPressionada, DiscoLento, VramCheia, LatenciaDriver, Temperatura,
}

public sealed record EventoDetectado(
    TipoEvento Tipo,
    CategoriaEvento Categoria,
    DateTime Inicio,
    DateTime? Fim,                 // null = em andamento
    double ValorPico,
    string Titulo,
    string Descricao,
    int? Pid = null,
    string? Processo = null);

/// <summary>Limiares iniciais. São pontos de partida, não verdades: ajustáveis conforme os dados reais.</summary>
public sealed record LimiaresDeteccao
{
    public double AtrasoSistemaMs { get; init; } = 100;
    public double CpuPct { get; init; } = 95;
    public int CpuSegundos { get; init; } = 3;
    public double FilaPorNucleo { get; init; } = 2;
    public double MemoriaDisponivelPctMin { get; init; } = 5;
    public double CommitPctMax { get; init; } = 95;
    public double PaginasPorSegundo { get; init; } = 2000;   // ~8 MB/s lidos do disco por falta de página
    public int MemoriaSegundos { get; init; } = 3;
    public double DiscoLatenciaMs { get; init; } = 100;
    public double DiscoEtwLatenciaMs { get; init; } = 500;
    public int DiscoSegundos { get; init; } = 2;
    public double VramPct { get; init; } = 95;
    public int VramSegundos { get; init; } = 5;
    public double DpcMs { get; init; } = 2;
    public double IsrMs { get; init; } = 1;
    public double DpcPct { get; init; } = 5;
    public double CpuTemperaturaC { get; init; } = 90;       // Tjmax comum (ex.: Ryzen 5000 = 90 °C); configurável por CPU
    public int TemperaturaSegundos { get; init; } = 3;
    public int SegundosParaFechar { get; init; } = 5;
    /// <summary>IsHungAppWindow só acusa após ~5 s sem resposta: o início real é anterior ao aviso.</summary>
    public int AtrasoAvisoJanelaSegundos { get; init; } = 5;
    public int AgenteSemNoticiasSegundos { get; init; } = 10;
}

public sealed record JanelaTravada(int Pid, string Processo, string Titulo);

/// <summary>
/// Avalia cada amostra e sinais do agente, abrindo e fechando eventos. Não é thread-safe,
/// exceto <see cref="SinalJanelas"/> e <see cref="SinalMarcacao"/>, que podem vir de outra thread.
/// </summary>
public sealed class Detector
{
    private sealed class Condicao(TipoEvento tipo, int persistencia, Func<Amostra, (bool Ativa, double Valor, string Texto)> avaliar)
    {
        public TipoEvento Tipo { get; } = tipo;
        public int Persistencia { get; } = persistencia;
        public Func<Amostra, (bool, double, string)> Avaliar { get; } = avaliar;
        public int Consecutivas, Inativas;
        public DateTime PrimeiraAtiva;
        public EventoDetectado? Aberto;
    }

    private readonly LimiaresDeteccao _l;
    private readonly List<Condicao> _condicoes;
    private readonly object _travaSinais = new();
    private readonly List<DateTime> _marcacoes = new();
    private (DateTime Instante, List<JanelaTravada> Janelas)? _ultimoRelatorioJanelas;
    private readonly Dictionary<(int Pid, string Titulo), EventoDetectado> _janelasAbertas = new();

    public Detector(LimiaresDeteccao? limiares = null)
    {
        _l = limiares ?? new LimiaresDeteccao();
        int nucleos = Environment.ProcessorCount;
        _condicoes =
        [
            new(TipoEvento.AtrasoSistema, 1, a => a.Latencia is { } s
                ? (s.AtrasoMaxMs >= _l.AtrasoSistemaMs, s.AtrasoMaxMs, $"o sistema demorou {s.AtrasoMaxMs:F0} ms para atender uma tarefa que deveria levar {SondaLatencia.PeriodoMs} ms")
                : (false, 0, "")),
            new(TipoEvento.CpuSaturada, _l.CpuSegundos, a =>
            {
                bool cheia = a.Cpu.TempoTotalPct >= _l.CpuPct;
                bool fila = a.Cpu.FilaProcessador >= _l.FilaPorNucleo * nucleos;
                return (cheia || fila, a.Cpu.TempoTotalPct, $"CPU em {a.Cpu.TempoTotalPct:F0}% com {a.Cpu.FilaProcessador:F0} threads na fila");
            }),
            new(TipoEvento.MemoriaPressionada, _l.MemoriaSegundos, a =>
            {
                var m = a.Memoria;
                double dispPct = m.TotalMB > 0 ? m.DisponivelMB / m.TotalMB * 100 : 100;
                double commitPct = m.LimiteCommitMB > 0 ? m.CommitMB / m.LimiteCommitMB * 100 : 0;
                // Páginas lidas só contam como pressão de memória se a RAM estiver ficando curta;
                // com RAM sobrando elas são carregamento de programas/arquivos (verificado neste PC).
                bool ativa = dispPct < _l.MemoriaDisponivelPctMin || commitPct >= _l.CommitPctMax
                    || (m.PaginasEntradaSeg >= _l.PaginasPorSegundo && dispPct < 20);
                return (ativa, m.PaginasEntradaSeg, $"RAM disponível {m.DisponivelMB / 1024:F1} GB ({dispPct:F0}%), commit {commitPct:F0}%, {m.PaginasEntradaSeg:F0} páginas/s lidas do disco");
            }),
            new(TipoEvento.DiscoLento, _l.DiscoSegundos, a =>
            {
                var pior = a.Discos.OrderByDescending(d => Math.Max(d.LatenciaLeituraMs, d.LatenciaEscritaMs)).FirstOrDefault();
                double lat = pior is null ? 0 : Math.Max(pior.LatenciaLeituraMs, pior.LatenciaEscritaMs);
                double etw = a.Etw?.Discos.Count > 0 ? a.Etw.Discos.Max(d => d.LatenciaMaxMs) : 0;
                bool ativa = lat >= _l.DiscoLatenciaMs || etw >= _l.DiscoEtwLatenciaMs;
                return (ativa, Math.Max(lat, etw), pior is null ? "" : $"disco {pior.Nome}: tempo de resposta médio {lat:F0} ms, {pior.AtivoPct:F0}% ocupado, fila {pior.Fila:F0}" + (etw > 0 ? $"; operação mais lenta {etw:F0} ms" : ""));
            }),
            new(TipoEvento.VramCheia, _l.VramSegundos, a => a.Gpu is { VramUsadaMB: { } u, VramTotalMB: { } t } && t > 0
                ? (u / t * 100 >= _l.VramPct, u / t * 100, $"VRAM em {u:F0} de {t:F0} MB ({u / t * 100:F0}%)")
                : (false, 0, "")),
            new(TipoEvento.LatenciaDriver, 1, a =>
            {
                var e = a.Etw;
                bool ativa = a.Cpu.DpcPct >= _l.DpcPct || (e is not null && (e.DpcMaxMs >= _l.DpcMs || e.IsrMaxMs >= _l.IsrMs));
                string texto = e is null
                    ? $"{a.Cpu.DpcPct:F1}% da CPU em DPC"
                    : $"DPC mais longo {e.DpcMaxMs:F2} ms ({e.DpcMaxDriver ?? "driver desconhecido"}), interrupção mais longa {e.IsrMaxMs:F2} ms ({e.IsrMaxDriver ?? "driver desconhecido"}), {a.Cpu.DpcPct:F1}% da CPU em DPC";
                return (ativa, Math.Max(e?.DpcMaxMs ?? 0, e?.IsrMaxMs ?? 0), texto);
            }),
            new(TipoEvento.Temperatura, _l.TemperaturaSegundos, a =>
            {
                double? t = a.Sensores?.CpuTemperaturaC;
                var motivosGpu = a.Gpu?.MotivosReducaoClock.Where(m => m is "termico-sw" or "termico-hw" or "freio-energia-hw" or "reducao-hw").ToList() ?? [];
                bool ativa = t >= _l.CpuTemperaturaC || motivosGpu.Count > 0;
                var partes = new List<string>();
                if (t is not null) partes.Add($"CPU a {t:F0} °C");
                if (motivosGpu.Count > 0) partes.Add($"GPU reduzindo clock ({string.Join(", ", motivosGpu)}) a {a.Gpu?.TemperaturaC} °C");
                return (ativa, t ?? 0, string.Join("; ", partes));
            }),
        ];
    }

    /// <summary>Marcação manual (atalho do agente). Thread-safe.</summary>
    public void SinalMarcacao(DateTime instante) { lock (_travaSinais) _marcacoes.Add(instante); }

    /// <summary>Lista completa das janelas travadas agora (relatório periódico do agente). Thread-safe.</summary>
    public void SinalJanelas(DateTime instante, List<JanelaTravada> janelas) { lock (_travaSinais) _ultimoRelatorioJanelas = (instante, janelas); }

    public IEnumerable<EventoDetectado> Abertos =>
        _condicoes.Where(c => c.Aberto is not null).Select(c => c.Aberto!).Concat(_janelasAbertas.Values);

    /// <summary>Avalia a amostra. Devolve eventos que terminaram agora (com Fim) e os instantâneos (marcações).</summary>
    public List<EventoDetectado> Avaliar(Amostra a)
    {
        var fechados = new List<EventoDetectado>();

        foreach (var c in _condicoes)
        {
            var (ativa, valor, texto) = c.Avaliar(a);
            if (ativa)
            {
                if (c.Consecutivas == 0) c.PrimeiraAtiva = a.Instante;
                c.Consecutivas++; c.Inativas = 0;
                if (c.Aberto is null && c.Consecutivas >= c.Persistencia)
                {
                    // Atraso da sonda: o congelamento começou "atraso" ms antes da amostra que o revelou.
                    var inicio = c.Tipo == TipoEvento.AtrasoSistema ? c.PrimeiraAtiva.AddMilliseconds(-valor) : c.PrimeiraAtiva;
                    c.Aberto = new EventoDetectado(c.Tipo, Categoria(c.Tipo), inicio, null, valor, Titulo(c.Tipo), texto);
                }
                else if (c.Aberto is not null && valor > c.Aberto.ValorPico)
                    c.Aberto = c.Aberto with { ValorPico = valor, Descricao = texto }; // descrição do pior momento
            }
            else
            {
                c.Consecutivas = 0;
                if (c.Aberto is not null && ++c.Inativas >= _l.SegundosParaFechar)
                {
                    // Fim = última amostra ativa (as inativas só confirmam o término).
                    fechados.Add(c.Aberto with { Fim = a.Instante.AddSeconds(-_l.SegundosParaFechar) });
                    c.Aberto = null; c.Inativas = 0;
                }
            }
        }

        List<DateTime> marcacoes;
        (DateTime Instante, List<JanelaTravada> Janelas)? relatorio;
        lock (_travaSinais) { marcacoes = [.. _marcacoes]; _marcacoes.Clear(); relatorio = _ultimoRelatorioJanelas; }

        foreach (var m in marcacoes)
            fechados.Add(new EventoDetectado(TipoEvento.MarcacaoManual, CategoriaEvento.Sintoma, m, m, 0,
                Titulo(TipoEvento.MarcacaoManual), "você marcou um engasgo pelo atalho de teclado do agente"));

        fechados.AddRange(AvaliarJanelas(a.Instante, relatorio));
        return fechados;
    }

    private IEnumerable<EventoDetectado> AvaliarJanelas(DateTime agora, (DateTime Instante, List<JanelaTravada> Janelas)? relatorio)
    {
        // Sem notícias do agente: não dá para saber se a janela ainda está travada; encerra no último relatório.
        bool semNoticias = relatorio is null || (agora - relatorio.Value.Instante).TotalSeconds > _l.AgenteSemNoticiasSegundos;
        var atuais = semNoticias ? [] : relatorio!.Value.Janelas.ToDictionary(j => (j.Pid, j.Titulo));

        foreach (var (chave, j) in atuais)
            if (!_janelasAbertas.ContainsKey(chave))
                _janelasAbertas[chave] = new EventoDetectado(TipoEvento.ProgramaNaoRespondendo, CategoriaEvento.Sintoma,
                    relatorio!.Value.Instante.AddSeconds(-_l.AtrasoAvisoJanelaSegundos), null, 0, Titulo(TipoEvento.ProgramaNaoRespondendo),
                    $"a janela \"{j.Titulo}\" de {j.Processo} parou de responder", j.Pid, j.Processo);

        foreach (var chave in _janelasAbertas.Keys.Where(k => !atuais.ContainsKey(k)).ToList())
        {
            var e = _janelasAbertas[chave];
            _janelasAbertas.Remove(chave);
            var fim = relatorio?.Instante ?? agora;
            yield return e with { Fim = fim, ValorPico = (fim - e.Inicio).TotalSeconds };
        }
    }

    public static CategoriaEvento Categoria(TipoEvento t) =>
        t is TipoEvento.AtrasoSistema or TipoEvento.ProgramaNaoRespondendo or TipoEvento.MarcacaoManual ? CategoriaEvento.Sintoma : CategoriaEvento.Condicao;

    public static string Titulo(TipoEvento t) => t switch
    {
        TipoEvento.AtrasoSistema => "Sistema congelou",
        TipoEvento.ProgramaNaoRespondendo => "Programa não respondendo",
        TipoEvento.MarcacaoManual => "Engasgo marcado por você",
        TipoEvento.CpuSaturada => "CPU saturada",
        TipoEvento.MemoriaPressionada => "Memória sob pressão",
        TipoEvento.DiscoLento => "Disco lento",
        TipoEvento.VramCheia => "VRAM quase cheia",
        TipoEvento.LatenciaDriver => "Driver segurando a CPU (DPC/interrupção longa)",
        TipoEvento.Temperatura => "Temperatura alta / redução de clock",
        _ => t.ToString(),
    };
}
