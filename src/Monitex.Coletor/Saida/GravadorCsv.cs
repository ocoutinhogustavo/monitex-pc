using System.Globalization;
using Monitex.Nucleo.Coleta;

namespace Monitex.Coletor.Saida;

/// <summary>
/// Grava uma linha por amostra (métricas de sistema + o próprio monitor) para validação
/// contra fontes externas. Colunas fixadas na primeira amostra. Separador ';', decimal '.'.
/// </summary>
internal sealed class GravadorCsv : IDisposable
{
    private readonly StreamWriter _w;
    private List<string>? _colunas;

    public GravadorCsv(string caminho) => _w = new StreamWriter(caminho, append: false) { AutoFlush = true };

    public void Gravar(Amostra a, AmostraProcesso? proprio)
    {
        var v = Achatar(a, proprio);
        if (_colunas is null)
        {
            _colunas = v.Keys.ToList();
            _w.WriteLine(string.Join(';', _colunas));
        }
        _w.WriteLine(string.Join(';', _colunas.Select(c => v.TryGetValue(c, out var x) ? x : "")));
    }

    private static Dictionary<string, string> Achatar(Amostra a, AmostraProcesso? proprio)
    {
        var ci = CultureInfo.InvariantCulture;
        var d = new Dictionary<string, string>();
        void Por(string k, double? x) => d[k] = x?.ToString("0.###", ci) ?? "";

        d["instante"] = a.Instante.ToString("yyyy-MM-dd HH:mm:ss.fff", ci);
        Por("cpu_uso", a.Cpu.UsoTotalPct);
        Por("cpu_tempo", a.Cpu.TempoTotalPct);
        for (int i = 0; i < a.Cpu.UsoPorNucleoPct.Length; i++) Por($"cpu{i}_uso", a.Cpu.UsoPorNucleoPct[i]);
        Por("cpu_freq_mhz", a.Cpu.FrequenciaMHz);
        Por("cpu_fila", a.Cpu.FilaProcessador);
        Por("cpu_dpc", a.Cpu.DpcPct);
        Por("cpu_int", a.Cpu.InterrupcaoPct);
        Por("proc_cpu_soma", a.Processos.Sum(p => p.CpuPct));
        Por("mem_disp_mb", a.Memoria.DisponivelMB);
        Por("mem_commit_mb", a.Memoria.CommitMB);
        Por("mem_paginas_s", a.Memoria.PaginasEntradaSeg);
        foreach (var x in a.Discos)
        {
            string n = x.Nome.Replace(' ', '_').Replace(":", "");
            Por($"disco_{n}_ativo", x.AtivoPct);
            Por($"disco_{n}_leit_bs", x.LeituraBs);
            Por($"disco_{n}_escr_bs", x.EscritaBs);
            Por($"disco_{n}_latl_ms", x.LatenciaLeituraMs);
            Por($"disco_{n}_late_ms", x.LatenciaEscritaMs);
        }
        Por("rede_rx_bs", a.Redes.Sum(r => r.RecebidoBs));
        Por("rede_tx_bs", a.Redes.Sum(r => r.EnviadoBs));
        if (a.Gpu is { } g)
        {
            Por("gpu_uso", g.UsoPct);
            Por("gpu_win3d", g.Motor3dPct);
            Por("gpu_temp", g.TemperaturaC);
            Por("gpu_vram_mb", g.VramUsadaMB);
            Por("gpu_vram_res_mb", g.VramReservadaDriverMB);
            Por("gpu_vram_win_mb", g.VramDedicadaWindowsMB);
            Por("gpu_clock", g.ClockGraficoMHz);
        }
        Por("processos", a.TotalProcessos);
        Por("coleta_ms", a.DuracaoColetaMs);
        Por("proprio_cpu", proprio?.CpuPct);
        Por("proprio_mem_mb", proprio?.MemoriaPrivadaMB);
        return d;
    }

    public void Dispose() => _w.Dispose();
}
