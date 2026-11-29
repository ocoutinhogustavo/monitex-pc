namespace Monitex.Nucleo.Coleta;

// Convenção: valores null = "não foi possível medir". Nunca substituímos por estimativa.

public sealed record AmostraCpu(
    double UsoTotalPct,            // % Processor Utility (_Total), limitado a 100 como no Gerenciador de Tarefas
    double TempoTotalPct,          // % Processor Time (_Total), métrica clássica
    double[] UsoPorNucleoPct,      // por processador lógico (0..11)
    double? FrequenciaMHz,         // APROXIMADA: Processor Frequency x % Processor Performance (igual ao Gerenciador)
    double[] FrequenciaPorNucleoMHz,
    double DpcPct,                 // tempo de CPU em DPC (rotinas adiadas de drivers) - média de 1 s
    double InterrupcaoPct,         // tempo de CPU em interrupções de hardware - média de 1 s
    double FilaProcessador,        // threads prontas esperando CPU
    double TrocasContextoSeg);

public sealed record AmostraMemoria(
    double TotalMB,
    double DisponivelMB,
    double CommitMB,
    double LimiteCommitMB,
    double PaginasEntradaSeg);     // páginas lidas do disco por falta de página (hard faults)

public sealed record AmostraDisco(
    string Nome,
    double AtivoPct,               // 100 - % Idle Time
    double LeituraBs,
    double EscritaBs,
    double LatenciaLeituraMs,      // média do segundo (PDH)
    double LatenciaEscritaMs,
    double Fila);

public sealed record AmostraRede(string Nome, double RecebidoBs, double EnviadoBs, double BandaBitsSeg);

public sealed record AmostraGpu(
    string Nome,
    uint? UsoPct,
    uint? UsoControladorMemoriaPct,
    uint? TemperaturaC,
    double? VramUsadaMB,
    double? VramTotalMB,
    double? VramReservadaDriverMB, // reservada pelo driver (fora de "usada"); null se a NVML v2 não estiver disponível
    uint? ClockGraficoMHz,
    uint? ClockMemoriaMHz,
    uint? VentoinhaPct,
    double? EnergiaW,
    int? PState,
    IReadOnlyList<string> MotivosReducaoClock,
    // Pelos contadores do Windows (fonte independente da NVML, para comparação):
    double? Motor3dPct,
    double? MotorMaximoPct,
    double? VramDedicadaWindowsMB);

public sealed record AmostraProcesso(
    int Pid,
    string Nome,
    double CpuPct,                 // % da CPU TOTAL (12 threads = 100%), como no Gerenciador
    double MemoriaPrivadaMB,       // private working set (coluna "Memória" do Gerenciador)
    double WorkingSetMB,
    double CommitPrivadoMB,
    double LeituraEsBs,            // TODA E/S do processo (disco + rede + dispositivos), não só disco
    double EscritaEsBs,
    double FalhasDurasSeg,
    int Threads,
    int Handles,
    string? Tipo = null);          // ex.: "renderer", "gpu-process" para navegadores (lido da linha de comando)

/// <summary>Sensores do LibreHardwareMonitor. Cada campo é null quando o sensor não existe ou não pôde ser lido.</summary>
public sealed record AmostraSensores(
    double? CpuTemperaturaC,       // Tctl/Tdie
    double[] CcdTemperaturasC,
    double? CpuPotenciaW,          // Package (estimativa do próprio SMU da AMD)
    double? ClockMedioMHz,         // clock médio dos núcleos (real, por MSR)
    double? ClockEfetivoMedioMHz,  // clock "efetivo" (considera o tempo ocioso)
    double[] ClocksNucleosMHz,
    IReadOnlyList<LeituraNomeada> Ventoinhas,          // RPM
    IReadOnlyList<LeituraNomeada> TemperaturasPlaca,   // sensores genéricos do chip SuperIO (significado depende da placa)
    IReadOnlyList<LeituraNomeada> TemperaturasDiscos);

public sealed record LeituraNomeada(string Nome, double Valor);

/// <summary>Agregado de 1 s dos eventos ETW do kernel.</summary>
public sealed record AmostraEtw(
    double DpcMaxMs,
    string? DpcMaxDriver,
    int DpcsAcima1Ms,
    double IsrMaxMs,
    string? IsrMaxDriver,
    int IsrsAcima05Ms,
    IReadOnlyList<LatenciaDiscoEtw> Discos,
    IReadOnlyList<DiscoProcessoEtw> DiscoPorProcesso,
    long EventosPerdidos);

public sealed record LatenciaDiscoEtw(int Disco, int Operacoes, double LatenciaMediaMs, double LatenciaMaxMs);

/// <summary>E/S de disco físico atribuída ao processo. Gravações via cache aparecem como "System" (pid 4).</summary>
public sealed record DiscoProcessoEtw(int Pid, long BytesLidos, long BytesEscritos, double LatenciaMaxMs);

/// <summary>Sonda de responsividade: quanto uma thread comum atrasou para acordar.</summary>
public sealed record AmostraLatencia(double AtrasoMaxMs, double AtrasoMedioMs, int AtrasosAcima50Ms, int Medicoes);

public sealed record Amostra(
    DateTime Instante,
    AmostraCpu Cpu,
    AmostraMemoria Memoria,
    IReadOnlyList<AmostraDisco> Discos,
    IReadOnlyList<AmostraRede> Redes,
    AmostraGpu? Gpu,
    IReadOnlyList<AmostraProcesso> Processos,
    int TotalProcessos,
    double DuracaoColetaMs,
    AmostraSensores? Sensores = null,
    AmostraEtw? Etw = null,
    AmostraLatencia? Latencia = null);
