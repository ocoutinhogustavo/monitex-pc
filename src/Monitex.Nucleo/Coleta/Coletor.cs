using System.Diagnostics;

namespace Monitex.Nucleo.Coleta;

public sealed record OpcoesColetor(bool Sensores = true, bool Etw = true, bool Sonda = true, bool ClassificarProcessos = true);

/// <summary>Orquestra as fontes e produz uma <see cref="Amostra"/> por chamada.</summary>
public sealed class Coletor : IDisposable
{
    private readonly ColetorSistema _sistema = new();
    private readonly ColetorGpu _gpu = new();
    private readonly ColetorProcessos _processos = new();
    private readonly ColetorSensores? _sensores;
    private readonly ColetorEtw? _etw;
    private readonly SondaLatencia? _sonda;
    private readonly ClassificadorProcessos? _classificador;

    public IReadOnlyList<string> FalhasPdh => _sistema.Falhas;
    public string? MotivoGpuIndisponivel => _gpu.MotivoIndisponivel;

    public Coletor(OpcoesColetor? opcoes = null)
    {
        opcoes ??= new OpcoesColetor(Sensores: false, Etw: false, Sonda: false, ClassificarProcessos: false);
        if (opcoes.Sensores) _sensores = new ColetorSensores();
        if (opcoes.Etw) _etw = new ColetorEtw();
        if (opcoes.Sonda) _sonda = new SondaLatencia();
        if (opcoes.ClassificarProcessos) _classificador = new ClassificadorProcessos();
    }

    /// <summary>Estado de cada fonte, para exibir ao usuário (nada fica "silenciosamente" ausente).</summary>
    public IReadOnlyList<EstadoFonte> Fontes() =>
    [
        new("Contadores do Windows (PDH)", _sistema.Falhas.Count == 0, _sistema.Falhas.Count == 0 ? null : string.Join("; ", _sistema.Falhas)),
        new("GPU NVIDIA (NVML)", _gpu.Disponivel, _gpu.MotivoIndisponivel),
        new("Processos (NtQuerySystemInformation)", true, null),
        new("Sensores (LibreHardwareMonitor)", _sensores?.Disponivel == true, _sensores is null ? "desativado" : _sensores.MotivoIndisponivel),
        new("Eventos do kernel (ETW)", _etw?.Disponivel == true, _etw is null ? "desativado" : _etw.MotivoIndisponivel),
        new("Sonda de responsividade", _sonda is not null, _sonda is null ? "desativada" : (_sonda.AltaResolucao ? null : "timer de alta resolução indisponível; precisão ~16 ms")),
    ];

    public Amostra Coletar()
    {
        long inicio = Stopwatch.GetTimestamp();
        var instante = DateTime.Now;

        _sistema.Coletar();
        var processos = _processos.Coletar();
        if (_classificador is not null) processos = _classificador.Classificar(processos);
        var gpu = _gpu.Ler(_sistema.LerGpuWindows());

        return new Amostra(
            instante,
            _sistema.LerCpu(),
            _sistema.LerMemoria(),
            _sistema.LerDiscos(),
            _sistema.LerRedes(),
            gpu,
            processos,
            processos.Count,
            Stopwatch.GetElapsedTime(inicio).TotalMilliseconds,
            _sensores?.Ler(),
            _etw?.Fechar(),
            _sonda?.Fechar());
    }

    public void Dispose()
    {
        _sistema.Dispose();
        _gpu.Dispose();
        _processos.Dispose();
        _sensores?.Dispose();
        _etw?.Dispose();
        _sonda?.Dispose();
    }
}

public sealed record EstadoFonte(string Nome, bool Ativa, string? Observacao);
