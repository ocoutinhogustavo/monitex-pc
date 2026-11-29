using Monitex.Nucleo.Coleta;

namespace Monitex.Nucleo.Analise;

public sealed record LinhaComparacao(string Chave, string Metrica, string Unidade, double? Antes, double? Durante, double? Depois, double? Normal);

public sealed record ProcessoEnvolvido(int Pid, string Nome, string? Tipo, string Motivo);

public sealed record Hipotese(
    string Codigo,
    string Titulo,
    int Confianca,                 // 0..90: nunca 100, pois é correlação, não prova
    string NivelConfianca,         // Baixa / Média / Alta
    string Explicacao,
    IReadOnlyList<string> Evidencias,
    IReadOnlyList<ProcessoEnvolvido> Processos,
    string ComoInvestigar);

public sealed record Diagnostico(
    string Resumo,
    IReadOnlyList<Hipotese> Hipoteses,
    IReadOnlyList<LinhaComparacao> Comparacao,
    IReadOnlyList<ProcessoEnvolvido> ProcessosDestaque,
    IReadOnlyList<string> CondicoesSimultaneas,
    IReadOnlyList<string> Limitacoes);

/// <summary>
/// Gera hipóteses para um sintoma comparando as janelas antes / durante / depois com o normal.
/// Regra de ouro: tudo aqui é CORRELAÇÃO. A confiança mede o quanto o padrão coincide no
/// tempo com o sintoma, não uma prova de causa.
/// </summary>
public static class MotorDiagnostico
{
    public const int ConfiancaMaxima = 90;

    private static readonly string[] MetricasComparadas =
    [
        "cpu", "cpu_nucleo_max", "cpu_fila", "dpc_pct", "isr_pct", "dpc_max_ms", "isr_max_ms",
        "mem_disp_mb", "commit_pct", "paginas_s",
        "disco_ativo_max", "disco_lat_max_ms", "disco_etw_lat_max_ms",
        "gpu", "vram_pct", "cpu_temp", "gpu_temp", "cpu_clock", "atraso_max_ms",
    ];

    /// <param name="janela">Amostras de ~60 s antes até ~30 s depois do evento (ordem cronológica).</param>
    /// <param name="normal">Mediana recente de cada métrica (linha de base), quando conhecida.</param>
    /// <param name="condicoes">Condições (pressão de recurso) que se sobrepuseram à janela.</param>
    public static Diagnostico Diagnosticar(EventoDetectado evento, IReadOnlyList<Amostra> janela,
        IReadOnlyDictionary<string, double>? normal, IReadOnlyList<EventoDetectado> condicoes, double tjmax = 90)
    {
        normal ??= new Dictionary<string, double>();
        var (iniDurante, fimDurante) = JanelaDurante(evento);
        var antes = janela.Where(a => a.Instante >= iniDurante.AddSeconds(-55) && a.Instante < iniDurante.AddSeconds(-5)).ToList();
        var durante = janela.Where(a => a.Instante >= iniDurante && a.Instante <= fimDurante).ToList();
        var depois = janela.Where(a => a.Instante > fimDurante.AddSeconds(5) && a.Instante <= fimDurante.AddSeconds(30)).ToList();

        var limitacoes = new List<string>();
        if (durante.Count == 0)
        {
            // Durante um congelamento total o próprio coletor pode não ter conseguido amostrar.
            durante = janela.Where(a => a.Instante >= iniDurante.AddSeconds(-3) && a.Instante <= fimDurante.AddSeconds(3)).ToList();
            limitacoes.Add("Não houve amostra exatamente durante o evento (o próprio coletor pode ter sido atrasado); usei os segundos vizinhos.");
        }
        if (antes.Count == 0) limitacoes.Add("Sem dados suficientes de antes do evento (monitor recém-iniciado?).");
        if (depois.Count == 0) limitacoes.Add("Sem dados de depois do evento.");
        if (janela.All(a => a.Sensores is null)) limitacoes.Add("Temperatura e clock real da CPU não foram medidos (sensores indisponíveis).");
        if (janela.All(a => a.Etw is null)) limitacoes.Add("DPC/interrupções por driver e latência por operação de disco não foram medidos (ETW indisponível).");
        if (janela.All(a => a.Latencia is null)) limitacoes.Add("Sonda de responsividade indisponível.");

        var comparacao = MetricasComparadas.Select(k =>
        {
            var m = Metricas.PorChave[k];
            bool minimo = k is "mem_disp_mb" or "cpu_clock"; // para essas, o pior valor é o menor
            return new LinhaComparacao(k, m.Nome, m.Unidade,
                Media(antes, m), minimo ? Minimo(durante, m) : Maximo(durante, m), Media(depois, m),
                normal.TryGetValue(k, out var n) ? n : null);
        }).ToList();
        var c = comparacao.ToDictionary(l => l.Chave);

        var hipoteses = new List<Hipotese?>
        {
            HipoteseCpu(c, antes, durante),
            HipoteseMemoria(c, antes, durante),
            HipoteseDisco(c, antes, durante),
            HipoteseDriver(c, durante),
            HipoteseGpu(c, durante, evento),
            HipoteseTemperatura(c, durante, tjmax),
        }.OfType<Hipotese>().OrderByDescending(h => h.Confianca).ToList();

        // Condições detectadas que se sobrepõem reforçam a hipótese correspondente.
        var nomesCondicoes = condicoes.Select(x => $"{x.Titulo}: {x.Descricao} ({x.Inicio:HH:mm:ss}–{x.Fim:HH:mm:ss})").ToList();
        hipoteses = hipoteses.Select(h => Reforcar(h, condicoes)).OrderByDescending(h => h.Confianca).ToList();

        if (hipoteses.Count == 0)
            hipoteses.Add(new Hipotese("nenhuma", "Nenhum recurso medido mostrou anomalia", 0, "—",
                "CPU, memória, disco, GPU e drivers ficaram dentro do normal durante o evento. A causa pode estar em algo que este monitor não enxerga.",
                [],
                [],
                "Possibilidades fora do alcance da medição: travamento interno do próprio programa (ex.: aguardando a rede ou um servidor), " +
                "compilação de shaders em jogos, problemas de USB/áudio, energia instável, BIOS/firmware. " +
                "Se se repetir, marque pelo atalho do agente no momento exato e veja se há um padrão de horário ou de programa aberto."));

        var destaque = ProcessosDestaque(antes, durante);
        if (evento.Pid is { } pid && destaque.All(p => p.Pid != pid))
            destaque.Insert(0, new ProcessoEnvolvido(pid, evento.Processo ?? "?", null, "é o programa que parou de responder"));

        string quando = evento.Fim is { } f && (f - evento.Inicio).TotalSeconds >= 1
            ? $"{evento.Inicio:dd/MM HH:mm:ss}, por {(f - evento.Inicio).TotalSeconds:F0} s"
            : $"{evento.Inicio:dd/MM HH:mm:ss}";
        var principal = hipoteses[0];
        string resumo = principal.Codigo == "nenhuma"
            ? $"{evento.Titulo} em {quando}. Nenhum recurso medido estava anormal nesse momento."
            : $"{evento.Titulo} em {quando}. Possível causa mais provável: {MinusculaInicial(principal.Titulo)} (confiança {principal.NivelConfianca.ToLowerInvariant()}; é correlação, não prova).";

        return new Diagnostico(resumo, hipoteses, comparacao, destaque, nomesCondicoes, limitacoes);
    }

    /// <summary>Período em que procuramos a causa. A causa costuma começar um pouco antes do sintoma.</summary>
    public static (DateTime Inicio, DateTime Fim) JanelaDurante(EventoDetectado e) => e.Tipo switch
    {
        // O usuário aperta o atalho DEPOIS de perceber: olhamos os 15 s anteriores.
        TipoEvento.MarcacaoManual => (e.Inicio.AddSeconds(-15), e.Inicio),
        _ => (e.Inicio.AddSeconds(-5), e.Fim ?? e.Inicio),
    };

    // ------------------------------------------------------------------ hipóteses

    private static Hipotese? HipoteseCpu(Dictionary<string, LinhaComparacao> c, List<Amostra> antes, List<Amostra> durante)
    {
        var cpu = c["cpu"]; var fila = c["cpu_fila"]; var nucleo = c["cpu_nucleo_max"];
        int n = Environment.ProcessorCount;
        bool saturada = cpu.Durante >= 90;
        bool filaLonga = fila.Durante >= 2 * n;
        if (!saturada && !filaLonga) return null;

        int conf = Pontuar(cpu.Durante ?? 0, 90, 100, cpu.Antes, cpu.Depois);
        if (filaLonga) conf += 10;
        var ev = new List<string> { $"CPU chegou a {cpu.Durante:F0}% (antes {Fmt(cpu.Antes)}%, depois {Fmt(cpu.Depois)}%{(cpu.Normal is { } n0 ? $", normal {n0:F0}%" : "")})" };
        if (filaLonga) ev.Add($"{fila.Durante:F0} threads esperando vez na CPU (com {n} processadores lógicos, acima de {2 * n} indica disputa)");
        if (nucleo.Durante >= 99 && cpu.Durante < 90) ev.Add("pelo menos um núcleo ficou em 100%");

        return Criar("cpu", "CPU sobrecarregada", conf,
            "A CPU ficou praticamente sem folga. Quando todos os núcleos estão ocupados, programas e a própria interface do Windows esperam a vez para rodar, o que se percebe como engasgo.",
            ev, TopDelta(antes, durante, p => p.CpuPct, "CPU", "%", 2),
            "Veja na aba Processos quem estava no topo nesse horário. Se for sempre o mesmo programa, verifique atualizações dele, extensões (no caso do navegador) ou tarefas agendadas (antivírus, Windows Update, indexação).");
    }

    private static Hipotese? HipoteseMemoria(Dictionary<string, LinhaComparacao> c, List<Amostra> antes, List<Amostra> durante)
    {
        var disp = c["mem_disp_mb"]; var commit = c["commit_pct"]; var pag = c["paginas_s"];
        double total = durante.FirstOrDefault()?.Memoria.TotalMB ?? 0;
        bool pouca = total > 0 && disp.Durante < total * 0.10;
        bool commitAlto = commit.Durante >= 90;
        bool paginando = pag.Durante >= 1000;
        if (!pouca && !commitAlto && !paginando) return null;

        int conf = paginando ? Pontuar(pag.Durante ?? 0, 1000, 5000, pag.Antes, pag.Depois) : 30;
        if (pouca) conf += 15;
        if (commitAlto) conf += 10;
        var ev = new List<string>();
        if (pouca) ev.Add($"RAM disponível caiu para {disp.Durante / 1024:F1} GB de {total / 1024:F0} GB (antes {Fmt(disp.Antes / 1024, "F1")} GB)");
        if (commitAlto) ev.Add($"memória comprometida em {commit.Durante:F0}% do limite (RAM + arquivo de paginação)");
        if (paginando) ev.Add($"{pag.Durante:F0} páginas/s lidas do disco (antes {Fmt(pag.Antes)}/s). Isso inclui carregamento de programas, não só falta de RAM");

        var processos = TopDelta(antes, durante, p => p.MemoriaPrivadaMB, "memória", "MB", 200)
            .Concat(TopDelta(antes, durante, p => p.FalhasDurasSeg, "páginas lidas do disco", "/s", 100)).Take(6).ToList();

        // Páginas lidas com RAM sobrando = programas/arquivos sendo carregados, não falta de memória.
        // (Achado real: compilar um script gerou 30 mil páginas/s com 50% de RAM livre.)
        if (!pouca && !commitAlto)
            return Criar("carregamento", "Carregamento intenso de programas/arquivos do disco", Math.Min(conf, 40),
                "Muitas páginas foram lidas do disco, mas a RAM NÃO estava escassa. Isso costuma ser um programa abrindo ou carregando arquivos grandes. Só causa engasgo se o disco estiver lento ao mesmo tempo.",
                ev, TopDelta(antes, durante, p => p.FalhasDurasSeg, "páginas lidas do disco", "/s", 100),
                "Veja qual processo aparece acima. Se o engasgo coincide sempre com a abertura de um programa, o disco onde ele está instalado é o suspeito (compare o tempo de resposta do disco no mesmo horário).");

        return Criar("memoria", "Falta de memória / paginação", conf,
            "Quando a RAM fica escassa, o Windows tira dados da memória e os busca de novo no disco, o que é milhares de vezes mais lento. Isso causa engasgos generalizados.",
            ev, processos,
            "Veja quais processos mais cresceram em memória. Navegadores com muitas abas são candidatos comuns. Se a RAM disponível vive baixa, feche programas em segundo plano ou investigue vazamentos (um processo que só cresce).");
    }

    private static Hipotese? HipoteseDisco(Dictionary<string, LinhaComparacao> c, List<Amostra> antes, List<Amostra> durante)
    {
        var lat = c["disco_lat_max_ms"]; var etw = c["disco_etw_lat_max_ms"]; var ativo = c["disco_ativo_max"];
        bool lento = lat.Durante >= 50 || etw.Durante >= 100;
        bool lotado = ativo.Durante >= 95 && durante.Any(a => a.Discos.Any(d => d.Fila >= 4));
        if (!lento && !lotado) return null;

        int conf = Pontuar(Math.Max(lat.Durante ?? 0, (etw.Durante ?? 0) / 2), 50, 300, lat.Antes, lat.Depois);
        if (lotado) conf += 10;
        var pior = durante.SelectMany(a => a.Discos).OrderByDescending(d => Math.Max(d.LatenciaLeituraMs, d.LatenciaEscritaMs)).First();
        var ev = new List<string> { $"disco {pior.Nome}: tempo de resposta de até {Math.Max(pior.LatenciaLeituraMs, pior.LatenciaEscritaMs):F0} ms (antes {Fmt(lat.Antes)} ms{(lat.Normal is { } n1 ? $", normal {n1:F0} ms" : "")})" };
        if (etw.Durante > 0) ev.Add($"a operação de disco mais lenta levou {etw.Durante:F0} ms (ETW)");
        if (lotado) ev.Add($"disco {ativo.Durante:F0}% ocupado com fila de pedidos");

        var processos = TopDelta(antes, durante, p => p.LeituraEsBs + p.EscritaEsBs, "E/S (disco+rede)", "B/s", 1024 * 1024);
        processos.AddRange(ProcessosEtwDisco(durante));
        return Criar("disco", "Disco lento ou sobrecarregado", conf,
            "Programas que precisam ler ou gravar algo ficam parados esperando o disco. Com o disco lento, até abrir menus pode travar.",
            ev, processos.DistinctBy(p => p.Pid).Take(6).ToList(),
            "Veja quais processos faziam mais E/S. Gravações via cache aparecem como \"System\". Disco quase cheio, SSD SATA sem cache DRAM sob gravação contínua, antivírus e Windows Update são suspeitos comuns. Compare com o tempo de resposta normal do mesmo disco no Histórico.");
    }

    private static Hipotese? HipoteseDriver(Dictionary<string, LinhaComparacao> c, List<Amostra> durante)
    {
        var dpcMs = c["dpc_max_ms"]; var isrMs = c["isr_max_ms"]; var dpcPct = c["dpc_pct"];
        bool longo = dpcMs.Durante >= 1 || isrMs.Durante >= 0.5;
        bool muito = dpcPct.Durante >= 3;
        if (!longo && !muito) return null;

        int conf = Pontuar(Math.Max(dpcMs.Durante ?? 0, (isrMs.Durante ?? 0) * 2), 1, 10, dpcMs.Antes, dpcMs.Depois);
        if (muito) conf += 10;
        var drivers = durante.Where(a => a.Etw is not null)
            .SelectMany(a => new[] { (a.Etw!.DpcMaxDriver, a.Etw.DpcMaxMs), (a.Etw.IsrMaxDriver, a.Etw.IsrMaxMs) })
            .Where(x => x.Item1 is not null && x.Item2 >= 0.5)
            .GroupBy(x => x.Item1!).Select(g => $"{g.Key} (até {g.Max(x => x.Item2):F2} ms)").ToList();
        var ev = new List<string>();
        if (dpcMs.Durante > 0) ev.Add($"DPC mais longo: {dpcMs.Durante:F2} ms (antes {Fmt(dpcMs.Antes, "F2")} ms)");
        if (isrMs.Durante > 0) ev.Add($"interrupção mais longa: {isrMs.Durante:F2} ms");
        if (muito) ev.Add($"{dpcPct.Durante:F1}% da CPU gasta em DPC");
        if (drivers.Count > 0) ev.Add("drivers envolvidos: " + string.Join(", ", drivers));

        return Criar("driver", "Driver segurando a CPU", conf,
            "Drivers (placa de vídeo, rede, áudio, USB, armazenamento) executam rotinas de prioridade máxima. Se uma demora, nada mais roda naquele núcleo, o que causa engasgos curtos, picotes de áudio e travadas de mouse.",
            ev, [],
            "Atualize ou reinstale o driver citado. ndis.sys/tcpip.sys apontam rede (Wi-Fi/Ethernet), nvlddmkm.sys aponta o driver NVIDIA, storport/stornvme o disco, HDAudBus/portcls o áudio. A ferramenta gratuita LatencyMon ajuda a confirmar.");
    }

    private static Hipotese? HipoteseGpu(Dictionary<string, LinhaComparacao> c, List<Amostra> durante, EventoDetectado evento)
    {
        var gpu = c["gpu"]; var vram = c["vram_pct"];
        bool saturada = gpu.Durante >= 98;
        bool vramCheia = vram.Durante >= 95;
        if (!saturada && !vramCheia) return null;

        // GPU a 100% é normal em jogos; por si só explica queda de FPS, não o PC inteiro congelar.
        int conf = vramCheia ? Pontuar(vram.Durante ?? 0, 95, 100, vram.Antes, vram.Depois) : Math.Min(40, Pontuar(gpu.Durante ?? 0, 98, 100, gpu.Antes, gpu.Depois));
        var ev = new List<string>();
        if (saturada) ev.Add($"GPU em {gpu.Durante:F0}% (antes {Fmt(gpu.Antes)}%)");
        if (vramCheia) ev.Add($"VRAM em {vram.Durante:F0}% do total; quando acaba, texturas vão para a RAM pelo barramento PCIe, que é muito mais lento");
        return Criar("gpu", vramCheia ? "Memória de vídeo (VRAM) esgotada" : "GPU no limite", conf,
            vramCheia
                ? "Com a VRAM cheia, o driver troca dados com a RAM do sistema, o que causa engasgos em jogos e vídeos."
                : "A GPU estava totalmente ocupada. Isso costuma causar queda de FPS, mas raramente congela o Windows inteiro.",
            ev, [],
            vramCheia
                ? "Reduza a qualidade de texturas no jogo ou feche programas que usam a GPU (navegador com aceleração de hardware, Discord, streams)."
                : "Normal em jogos. Se acontecer fora de jogos, veja na aba Processos quem usa a GPU (o navegador e players de vídeo são comuns).");
    }

    private static Hipotese? HipoteseTemperatura(Dictionary<string, LinhaComparacao> c, List<Amostra> durante, double tjmax)
    {
        var temp = c["cpu_temp"];
        var motivosGpu = durante.SelectMany(a => a.Gpu?.MotivosReducaoClock ?? []).Where(m => m is "termico-sw" or "termico-hw" or "freio-energia-hw" or "reducao-hw").Distinct().ToList();
        bool quente = temp.Durante >= tjmax - 5; // a partir de 5 °C abaixo da máxima
        if (!quente && motivosGpu.Count == 0) return null;

        int conf = quente ? Pontuar(temp.Durante ?? 0, tjmax - 5, tjmax + 5, temp.Antes, temp.Depois) : 45;
        var ev = new List<string>();
        if (quente) ev.Add($"CPU a {temp.Durante:F0} °C (temperatura máxima configurada: {tjmax:F0} °C; perto dela o processador reduz o clock)");
        var clock = c["cpu_clock"];
        if (clock is { Durante: { } clk, Antes: { } clkAntes })
        {
            if (clk < clkAntes * 0.8) { ev.Add($"clock médio caiu de {clkAntes:F0} para {clk:F0} MHz"); conf += 10; }
            else if (quente && temp.Durante < tjmax && motivosGpu.Count == 0)
            {
                // Achado real: com carga de CPU a temperatura subiu para 85 °C e o clock até SUBIU.
                // Sem queda de clock não houve redução térmica: a temperatura é consequência da carga, não causa.
                conf = Math.Min(conf, 25);
                ev.Add($"porém o clock não caiu ({clkAntes:F0} → {clk:F0} MHz): não houve redução por temperatura; a alta provavelmente é consequência da carga");
            }
        }
        if (motivosGpu.Count > 0) ev.Add("GPU reduzindo clock por: " + string.Join(", ", motivosGpu));
        return Criar("temperatura", "Superaquecimento / redução de clock", conf,
            "Ao chegar no limite térmico, o processador reduz a velocidade para se proteger, e o desempenho cai de repente.",
            ev, [],
            "Verifique o cooler (poeira, pasta térmica, se a ventoinha gira), o fluxo de ar do gabinete e se o cooler está bem assentado. Temperatura alta mesmo com pouca carga indica um problema de refrigeração.");
    }

    // ------------------------------------------------------------------ auxiliares

    /// <summary>
    /// Pontua a coincidência temporal: valor alto DURANTE e normal antes E depois = padrão
    /// fortemente associado ao sintoma. Alto o tempo todo = condição crônica, menos específica.
    /// </summary>
    internal static int Pontuar(double durante, double limiar, double extremo, double? antes, double? depois)
    {
        double intensidade = Math.Clamp((durante - limiar) / Math.Max(extremo - limiar, 1e-9), 0, 1);
        int conf = 30 + (int)(intensidade * 25);
        bool antesNormal = antes is { } a && a < limiar * 0.8;
        bool depoisNormal = depois is { } d && d < limiar * 0.8;
        if (antesNormal && depoisNormal) conf += 25;       // começou e terminou junto com o sintoma
        else if (antesNormal || depoisNormal) conf += 10;
        else if (antes is not null && depois is not null) conf -= 15; // já estava assim: crônico
        return conf;
    }

    private static Hipotese Criar(string codigo, string titulo, int conf, string explicacao, List<string> ev, IReadOnlyList<ProcessoEnvolvido> processos, string investigar)
    {
        conf = Math.Clamp(conf, 5, ConfiancaMaxima);
        return new Hipotese(codigo, titulo, conf, Nivel(conf), explicacao, ev, processos, investigar);
    }

    /// <summary>"Falta de memória" -> "falta de memória", mas mantém siglas: "CPU sobrecarregada" fica igual.</summary>
    internal static string MinusculaInicial(string t) =>
        t.Length > 1 && char.IsUpper(t[0]) && !char.IsUpper(t[1]) ? char.ToLowerInvariant(t[0]) + t[1..] : t;

    public static string Nivel(int conf) => conf >= 70 ? "Alta" : conf >= 40 ? "Média" : "Baixa";

    private static Hipotese Reforcar(Hipotese h, IReadOnlyList<EventoDetectado> condicoes)
    {
        var tipo = h.Codigo switch
        {
            "cpu" => TipoEvento.CpuSaturada, "memoria" => TipoEvento.MemoriaPressionada, "disco" => TipoEvento.DiscoLento,
            "driver" => TipoEvento.LatenciaDriver, "gpu" => TipoEvento.VramCheia, "temperatura" => TipoEvento.Temperatura,
            _ => (TipoEvento?)null,
        };
        if (tipo is null || condicoes.All(x => x.Tipo != tipo)) return h;
        int conf = Math.Min(ConfiancaMaxima, h.Confianca + 10);
        return h with { Confianca = conf, NivelConfianca = Nivel(conf), Evidencias = [.. h.Evidencias, "a condição foi detectada de forma sustentada no mesmo período"] };
    }

    private static List<ProcessoEnvolvido> TopDelta(List<Amostra> antes, List<Amostra> durante, Func<AmostraProcesso, double> valor, string nome, string unidade, double minimo, double variacaoMinima = 0)
    {
        // Durante = PICO do processo (a média dilui: um congelamento de 5 s numa janela de 10 s
        // mostrava 15,9% para um processo que chegou a 98%). Antes = média (o comportamento habitual).
        var mediaAntes = MediaPorProcesso(antes, valor);
        return PicoPorProcesso(durante, valor)
            .Select(kv => (kv.Key, Durante: kv.Value, Antes: mediaAntes.GetValueOrDefault(kv.Key)))
            .Where(x => x.Durante >= minimo && x.Durante - x.Antes >= variacaoMinima)
            .OrderByDescending(x => x.Durante - x.Antes).ThenByDescending(x => x.Durante)
            .Take(4)
            .Select(x =>
            {
                var p = durante.SelectMany(a => a.Processos).First(q => q.Pid == x.Key.Pid && q.Nome == x.Key.Nome);
                return new ProcessoEnvolvido(p.Pid, p.Nome, p.Tipo, $"{nome}: pico de {FmtValor(x.Durante, unidade)} durante o evento (média antes: {FmtValor(x.Antes, unidade)})");
            }).ToList();
    }

    private static IEnumerable<ProcessoEnvolvido> ProcessosEtwDisco(List<Amostra> durante)
    {
        var nomes = durante.SelectMany(a => a.Processos).GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        return durante.Where(a => a.Etw is not null).SelectMany(a => a.Etw!.DiscoPorProcesso)
            .Where(d => d.Pid > 4)
            .GroupBy(d => d.Pid)
            .Select(g => (Pid: g.Key, Bytes: g.Sum(x => x.BytesLidos + x.BytesEscritos), Lat: g.Max(x => x.LatenciaMaxMs)))
            .OrderByDescending(x => x.Bytes).Take(3)
            .Select(x => new ProcessoEnvolvido(x.Pid, nomes.TryGetValue(x.Pid, out var p) ? p.Nome : $"pid {x.Pid}", nomes.GetValueOrDefault(x.Pid)?.Tipo,
                $"disco físico (ETW): {FmtValor(x.Bytes, "B")} no período, operação mais lenta {x.Lat:F0} ms"));
    }

    private static List<ProcessoEnvolvido> ProcessosDestaque(List<Amostra> antes, List<Amostra> durante) =>
        // Só quem MUDOU de fato (achado real: listava processos com 313 MB antes e 312 MB durante).
        TopDelta(antes, durante, p => p.CpuPct, "CPU", "%", 1, variacaoMinima: 3)
            .Concat(TopDelta(antes, durante, p => p.MemoriaPrivadaMB, "memória", "MB", 300, variacaoMinima: 100))
            .Concat(TopDelta(antes, durante, p => p.LeituraEsBs + p.EscritaEsBs, "E/S", "B/s", 5 * 1024 * 1024, variacaoMinima: 2 * 1024 * 1024))
            .DistinctBy(p => p.Pid).Take(8).ToList();

    private static Dictionary<(int Pid, string Nome), double> MediaPorProcesso(List<Amostra> amostras, Func<AmostraProcesso, double> valor)
    {
        if (amostras.Count == 0) return new();
        return amostras.SelectMany(a => a.Processos)
            .GroupBy(p => (p.Pid, p.Nome))
            .ToDictionary(g => g.Key, g => g.Sum(valor) / amostras.Count);
    }

    private static Dictionary<(int Pid, string Nome), double> PicoPorProcesso(List<Amostra> amostras, Func<AmostraProcesso, double> valor) =>
        amostras.SelectMany(a => a.Processos).GroupBy(p => (p.Pid, p.Nome)).ToDictionary(g => g.Key, g => g.Max(valor));

    private static double? Media(List<Amostra> xs, Metrica m)
    {
        var v = xs.Select(m.Extrair).OfType<double>().ToList();
        return v.Count > 0 ? v.Average() : null;
    }
    private static double? Maximo(List<Amostra> xs, Metrica m) { var v = xs.Select(m.Extrair).OfType<double>().ToList(); return v.Count > 0 ? v.Max() : null; }
    private static double? Minimo(List<Amostra> xs, Metrica m) { var v = xs.Select(m.Extrair).OfType<double>().ToList(); return v.Count > 0 ? v.Min() : null; }

    private static string Fmt(double? v, string f = "F0") => v?.ToString(f) ?? "?";

    private static string FmtValor(double v, string unidade) => unidade switch
    {
        "B/s" => v >= 1048576 ? $"{v / 1048576:F1} MB/s" : $"{v / 1024:F0} KB/s",
        "B" => v >= 1048576 ? $"{v / 1048576:F1} MB" : $"{v / 1024:F0} KB",
        "%" => $"{v:F1}%",
        "MB" => $"{v:F0} MB",
        _ => $"{v:F0}{unidade}",
    };
}
