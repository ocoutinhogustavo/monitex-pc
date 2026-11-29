using Monitex.Nucleo.Coleta;

namespace Monitex.Nucleo.Analise;

/// <summary>
/// Métrica escalar extraída de uma amostra. A mesma definição alimenta o banco (uma coluna
/// por métrica), os gráficos e o diagnóstico. Null = não medido (nunca vira zero).
/// </summary>
public sealed record Metrica(string Chave, string Nome, string Unidade, Func<Amostra, double?> Extrair);

public static class Metricas
{
    public static readonly Metrica[] Todas =
    [
        new("cpu", "CPU (tempo ocupado)", "%", a => a.Cpu.TempoTotalPct),
        new("cpu_util", "CPU (como no Gerenciador)", "%", a => a.Cpu.UsoTotalPct),
        new("cpu_nucleo_max", "Núcleo mais ocupado", "%", a => a.Cpu.UsoPorNucleoPct.Length > 0 ? a.Cpu.UsoPorNucleoPct.Max() : null),
        new("cpu_fila", "Fila de threads esperando CPU", "", a => a.Cpu.FilaProcessador),
        new("dpc_pct", "CPU em DPC (drivers)", "%", a => a.Cpu.DpcPct),
        new("isr_pct", "CPU em interrupções", "%", a => a.Cpu.InterrupcaoPct),
        new("cpu_temp", "Temperatura da CPU", "°C", a => a.Sensores?.CpuTemperaturaC),
        new("cpu_clock", "Clock médio da CPU", "MHz", a => a.Sensores?.ClockMedioMHz),
        new("cpu_freq_aprox", "Frequência da CPU (aprox., Windows)", "MHz", a => a.Cpu.FrequenciaMHz),
        new("cpu_pot", "Potência da CPU", "W", a => a.Sensores?.CpuPotenciaW),
        new("mem_disp_mb", "RAM disponível", "MB", a => a.Memoria.DisponivelMB),
        new("mem_usada_pct", "RAM em uso", "%", a => a.Memoria.TotalMB > 0 ? (a.Memoria.TotalMB - a.Memoria.DisponivelMB) / a.Memoria.TotalMB * 100 : null),
        new("commit_pct", "Memória comprometida (commit)", "%", a => a.Memoria.LimiteCommitMB > 0 ? a.Memoria.CommitMB / a.Memoria.LimiteCommitMB * 100 : null),
        new("paginas_s", "Páginas lidas do disco (falta de RAM/arquivos)", "/s", a => a.Memoria.PaginasEntradaSeg),
        new("disco_ativo_max", "Disco mais ocupado", "%", a => a.Discos.Count > 0 ? a.Discos.Max(d => d.AtivoPct) : null),
        new("disco_lat_max_ms", "Tempo de resposta do disco (pior disco)", "ms", a => a.Discos.Count > 0 ? a.Discos.Max(d => Math.Max(d.LatenciaLeituraMs, d.LatenciaEscritaMs)) : null),
        new("disco_leit_bs", "Leitura de disco (todos)", "B/s", a => a.Discos.Sum(d => d.LeituraBs)),
        new("disco_escr_bs", "Escrita de disco (todos)", "B/s", a => a.Discos.Sum(d => d.EscritaBs)),
        new("disco_etw_lat_max_ms", "Operação de disco mais lenta (ETW)", "ms", a => a.Etw is { } e ? (e.Discos.Count > 0 ? e.Discos.Max(d => d.LatenciaMaxMs) : 0) : null),
        new("rede_rx_bs", "Rede: recebido", "B/s", a => a.Redes.Sum(r => r.RecebidoBs)),
        new("rede_tx_bs", "Rede: enviado", "B/s", a => a.Redes.Sum(r => r.EnviadoBs)),
        new("gpu", "GPU", "%", a => a.Gpu?.UsoPct),
        new("gpu_temp", "Temperatura da GPU", "°C", a => a.Gpu?.TemperaturaC),
        new("vram_mb", "VRAM usada", "MB", a => a.Gpu?.VramUsadaMB),
        new("vram_pct", "VRAM usada", "%", a => a.Gpu is { VramUsadaMB: { } u, VramTotalMB: { } t } && t > 0 ? u / t * 100 : null),
        new("gpu_clock", "Clock da GPU", "MHz", a => a.Gpu?.ClockGraficoMHz),
        new("atraso_max_ms", "Atraso máximo do sistema (sonda)", "ms", a => a.Latencia?.AtrasoMaxMs),
        new("dpc_max_ms", "DPC mais longo (ETW)", "ms", a => a.Etw?.DpcMaxMs),
        new("isr_max_ms", "Interrupção mais longa (ETW)", "ms", a => a.Etw?.IsrMaxMs),
    ];

    public static readonly Dictionary<string, Metrica> PorChave = Todas.ToDictionary(m => m.Chave);

    public static Dictionary<string, double?> Extrair(Amostra a)
    {
        var d = new Dictionary<string, double?>(Todas.Length);
        foreach (var m in Todas)
        {
            double? v;
            try { v = m.Extrair(a); } catch { v = null; }
            d[m.Chave] = v is { } x && (double.IsNaN(x) || double.IsInfinity(x)) ? null : v;
        }
        return d;
    }
}
