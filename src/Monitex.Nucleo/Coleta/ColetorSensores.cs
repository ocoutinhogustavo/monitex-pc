using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace Monitex.Nucleo.Coleta;

/// <summary>
/// Sensores via LibreHardwareMonitor (driver PawnIO). Requer admin e o PawnIO instalado.
/// Nomes de sensores verificados no PC de desenvolvimento (Ryzen 5 5600 / B550M-PX / ITE IT8613E); outras CPUs/placas podem usar nomes diferentes.
/// </summary>
public sealed partial class ColetorSensores : IDisposable
{
    private readonly Computer? _pc;
    private DateTime _ultimaAtualizacaoDiscos = DateTime.MinValue;
    private static readonly TimeSpan IntervaloDiscos = TimeSpan.FromSeconds(60); // SMART é lento; temperatura de SSD muda devagar
    private IReadOnlyList<LeituraNomeada> _tempsDiscos = [];

    public bool Disponivel { get; }
    public string? MotivoIndisponivel { get; }

    public ColetorSensores()
    {
        if (!Environment.IsPrivilegedProcess) { MotivoIndisponivel = "requer administrador (rode como serviço ou elevado)"; return; }
        try
        {
            _pc = new Computer { IsCpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true };
            _pc.Open();
            var cpu = _pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            cpu?.Update();
            // Verificado em 28/11/2026: sem admin o LHM devolve 0 (não null) em temperatura/potência/clock.
            // Zero não é leitura válida para nenhum desses sensores, então exigimos valor > 0 E admin.
            bool temTemp = cpu?.Sensors.Any(s => s.SensorType == SensorType.Temperature && s.Value > 0) == true;
            Disponivel = temTemp && Environment.IsPrivilegedProcess;
            if (!temTemp)
                MotivoIndisponivel = Environment.IsPrivilegedProcess
                    ? "LHM sem leitura de temperatura (verifique se o driver PawnIO está instalado)"
                    : "requer administrador (rode como serviço ou elevado)";
        }
        catch (Exception e)
        {
            MotivoIndisponivel = "falha ao abrir LibreHardwareMonitor: " + e.Message;
        }
    }

    public AmostraSensores? Ler()
    {
        if (_pc is null || !Disponivel) return null;

        double? temp = null, potencia = null, clockMedio = null, clockEfetivo = null;
        var ccds = new List<double>();
        var clocks = new SortedDictionary<int, double>();
        var ventoinhas = new List<LeituraNomeada>();
        var tempsPlaca = new List<LeituraNomeada>();

        foreach (var h in _pc.Hardware)
        {
            switch (h.HardwareType)
            {
                case HardwareType.Cpu:
                    h.Update();
                    foreach (var s in h.Sensors)
                    {
                        if (s.Value is not float v || v <= 0) continue; // 0 = sem leitura (ver construtor)
                        switch (s.SensorType)
                        {
                            case SensorType.Temperature when s.Name.Contains("Tctl", StringComparison.Ordinal): temp = v; break;
                            case SensorType.Temperature when CcdRegex().IsMatch(s.Name): ccds.Add(v); break;
                            case SensorType.Power when s.Name == "Package": potencia = v; break;
                            case SensorType.Clock when s.Name == "Cores (Average)": clockMedio = v; break;
                            case SensorType.Clock when s.Name == "Cores (Average Effective)": clockEfetivo = v; break;
                            case SensorType.Clock when NucleoRegex().Match(s.Name) is { Success: true } m: clocks[int.Parse(m.Groups[1].Value)] = v; break;
                        }
                    }
                    break;

                case HardwareType.Motherboard:
                    h.Update();
                    foreach (var sub in h.SubHardware)
                    {
                        sub.Update();
                        foreach (var s in sub.Sensors)
                        {
                            if (s.Value is not float v) continue;
                            if (s.SensorType == SensorType.Fan && v > 0) ventoinhas.Add(new(s.Name, v));
                            else if (s.SensorType == SensorType.Temperature && v is > 0 and < 150) tempsPlaca.Add(new(s.Name, v));
                        }
                    }
                    break;
            }
        }

        if (DateTime.UtcNow - _ultimaAtualizacaoDiscos >= IntervaloDiscos)
        {
            _ultimaAtualizacaoDiscos = DateTime.UtcNow;
            var discos = new List<LeituraNomeada>();
            foreach (var h in _pc.Hardware.Where(h => h.HardwareType == HardwareType.Storage))
            {
                try
                {
                    h.Update();
                    var s = h.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Temperature && x.Value is not null
                        && !x.Name.Contains("Warning", StringComparison.Ordinal) && !x.Name.Contains("Critical", StringComparison.Ordinal));
                    if (s?.Value is float v && v > 0) discos.Add(new(h.Name.Trim(), v));
                }
                catch { /* um disco que falha não derruba os demais */ }
            }
            _tempsDiscos = discos;
        }

        return new AmostraSensores(temp, ccds.ToArray(), potencia, clockMedio, clockEfetivo, clocks.Values.ToArray(),
            ventoinhas, tempsPlaca, _tempsDiscos);
    }

    [GeneratedRegex(@"^CCD\d+")]
    private static partial Regex CcdRegex();

    [GeneratedRegex(@"^Core #(\d+)$")]
    private static partial Regex NucleoRegex();

    public void Dispose()
    {
        try { _pc?.Close(); } catch { }
    }
}
