using System.Text;
using Monitex.Nucleo.Coleta;

namespace Monitex.Coletor.Saida;

/// <summary>Painel de texto atualizado no lugar (sem limpar a tela, para não piscar).</summary>
internal static class Painel
{
    public static string Montar(Amostra a, AmostraProcesso? proprio, int topN)
    {
        var sb = new StringBuilder();
        var c = a.Cpu;
        sb.AppendLine($"Monitex - prova de coleta (Etapa 1)   {a.Instante:dd/MM/yyyy HH:mm:ss}   [Ctrl+C para sair]");
        sb.AppendLine(new string('-', 100));

        sb.AppendLine($"CPU  uso {c.UsoTotalPct,5:F1}%  (% Processor Time {c.TempoTotalPct,5:F1}%)   " +
                      $"freq ~{Fmt(c.FrequenciaMHz, "F0")} MHz (aprox.)   fila {c.FilaProcessador:F0}   trocas ctx {c.TrocasContextoSeg / 1000:F1}k/s");
        sb.Append("     núcleos:");
        for (int i = 0; i < c.UsoPorNucleoPct.Length; i++) sb.Append($" {c.UsoPorNucleoPct[i],3:F0}");
        sb.AppendLine("  %");
        sb.AppendLine($"     DPC {c.DpcPct:F2}%   interrupções {c.InterrupcaoPct:F2}%   temperatura: N/D (requer LibreHardwareMonitor - Etapa 2)");

        var m = a.Memoria;
        sb.AppendLine($"RAM  em uso {(m.TotalMB - m.DisponivelMB) / 1024,5:F1} GB de {m.TotalMB / 1024:F1} GB   disponível {m.DisponivelMB / 1024:F1} GB   " +
                      $"commit {m.CommitMB / 1024:F1}/{m.LimiteCommitMB / 1024:F1} GB   páginas lidas do disco {m.PaginasEntradaSeg:F0}/s");

        foreach (var d in a.Discos)
            sb.AppendLine($"DISCO {d.Nome,-6} ativo {d.AtivoPct,5:F1}%   L {Taxa(d.LeituraBs),10}  E {Taxa(d.EscritaBs),10}   " +
                          $"lat L {d.LatenciaLeituraMs,6:F2} ms  E {d.LatenciaEscritaMs,6:F2} ms   fila {d.Fila:F0}");

        foreach (var r in a.Redes)
            sb.AppendLine($"REDE {Cortar(r.Nome, 40),-40} ↓ {Taxa(r.RecebidoBs),10}  ↑ {Taxa(r.EnviadoBs),10}");

        if (a.Gpu is { } g)
        {
            sb.AppendLine($"GPU  {g.Nome}   uso {Fmt(g.UsoPct)}% (Windows 3D {Fmt(g.Motor3dPct, "F0")}%, máx motor {Fmt(g.MotorMaximoPct, "F0")}%)   " +
                          $"temp {Fmt(g.TemperaturaC)} °C   P{Fmt(g.PState)}");
            sb.AppendLine($"     VRAM {Fmt(g.VramUsadaMB, "F0")}/{Fmt(g.VramTotalMB, "F0")} MB (+{Fmt(g.VramReservadaDriverMB, "F0")} reservada driver; Windows dedicada {Fmt(g.VramDedicadaWindowsMB, "F0")} MB)   " +
                          $"ctrl. memória {Fmt(g.UsoControladorMemoriaPct)}%   clock {Fmt(g.ClockGraficoMHz)}/{Fmt(g.ClockMemoriaMHz)} MHz   " +
                          $"ventoinha {Fmt(g.VentoinhaPct)}%   energia {(g.EnergiaW is { } w ? $"{w:F1} W" : "N/D (sem sensor)")}");
            sb.AppendLine($"     redução de clock: {(g.MotivoReducaoTexto())}");
        }
        else sb.AppendLine("GPU  indisponível");

        sb.AppendLine(new string('-', 100));
        sb.AppendLine($"PROCESSOS ({a.TotalProcessos})  top {topN} por CPU     E/S = toda entrada/saída (disco+rede+dispositivos)");
        sb.AppendLine($"{"PID",7} {"Nome",-28} {"CPU%",6} {"Mem.priv",9} {"E/S leit.",11} {"E/S escr.",11} {"F.duras/s",9}");
        foreach (var p in a.Processos.OrderByDescending(p => p.CpuPct).ThenByDescending(p => p.MemoriaPrivadaMB).Take(topN))
            sb.AppendLine($"{p.Pid,7} {Cortar(p.Nome, 28),-28} {p.CpuPct,6:F1} {p.MemoriaPrivadaMB,6:F0} MB {Taxa(p.LeituraEsBs),11} {Taxa(p.EscritaEsBs),11} {p.FalhasDurasSeg,9:F0}");

        sb.AppendLine(new string('-', 100));
        if (proprio is not null)
            sb.AppendLine($"CONSUMO DO PRÓPRIO MONITOR: CPU {proprio.CpuPct:F2}%   memória privada {proprio.MemoriaPrivadaMB:F1} MB   " +
                          $"threads {proprio.Threads}   tempo de coleta {a.DuracaoColetaMs:F1} ms");
        return sb.ToString();
    }

    private static string MotivoReducaoTexto(this AmostraGpu g) =>
        g.MotivosReducaoClock.Count == 0 ? "nenhum" : string.Join(", ", g.MotivosReducaoClock);

    public static string Taxa(double bs) => bs switch
    {
        >= 1024 * 1024 => $"{bs / (1024 * 1024):F1} MB/s",
        >= 1024 => $"{bs / 1024:F0} KB/s",
        _ => $"{bs:F0} B/s",
    };

    private static string Fmt<T>(T? v) where T : struct => v?.ToString() ?? "N/D";
    private static string Fmt(double? v, string f) => v?.ToString(f) ?? "N/D";
    private static string Cortar(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
