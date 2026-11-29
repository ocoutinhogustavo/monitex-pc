using Monitex.Nucleo.Coleta;

namespace Monitex.Testes;

/// <summary>Amostras sintéticas com valores controlados.</summary>
internal static class Fabrica
{
    public static readonly DateTime T0 = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Local);

    public static Amostra Amostra(int segundo, double cpu = 10, double dispMB = 16000, double paginas = 0, double latDiscoMs = 1,
        double? atrasoMs = 0, double dpcMaxMs = 0.05, string? dpcDriver = null, double? cpuTemp = 60, double vramMB = 1500,
        IReadOnlyList<AmostraProcesso>? processos = null, double fila = 0)
    {
        processos ??= [Processo(100, "chrome.exe", 2), Processo(200, "explorer.exe", 0.5)];
        return new Amostra(
            T0.AddSeconds(segundo),
            new AmostraCpu(cpu, cpu, Enumerable.Repeat(cpu, 12).ToArray(), 3500, Enumerable.Repeat(3500.0, 12).ToArray(), 0.1, 0.2, fila, 20000),
            new AmostraMemoria(32000, dispMB, 20000, 38000, paginas),
            [new AmostraDisco("1 C:", 5, 0, 1000, latDiscoMs, latDiscoMs, 0)],
            [new AmostraRede("eth", 1000, 1000, 1e9)],
            new AmostraGpu("GTX", 10, 5, 45, vramMB, 4096, 90, 900, 3500, 0, null, 0, [], 10, 10, vramMB),
            processos, processos.Count, 10,
            new AmostraSensores(cpuTemp, cpuTemp is null ? [] : [cpuTemp.Value], 40, 4000, 900, [], [], [], []),
            new AmostraEtw(dpcMaxMs, dpcDriver, dpcMaxMs > 1 ? 1 : 0, 0.02, null, 0, [], [], 0),
            atrasoMs is null ? null : new AmostraLatencia(atrasoMs.Value, atrasoMs.Value / 2, atrasoMs >= 50 ? 1 : 0, 100));
    }

    public static AmostraProcesso Processo(int pid, string nome, double cpu, double memMB = 200, double es = 0, double falhas = 0) =>
        new(pid, nome, cpu, memMB, memMB, memMB, es, 0, falhas, 10, 100);
}
