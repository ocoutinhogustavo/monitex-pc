using System.Text;
using Monitex.Nucleo.Nativo;

namespace Monitex.Nucleo.Coleta;

/// <summary>GPU NVIDIA via NVML. Se a NVML não estiver disponível, Disponivel = false e o motivo fica registrado.</summary>
public sealed class ColetorGpu : IDisposable
{
    private readonly nint _dispositivo;
    private readonly string _nome = "?";
    private bool _memoriaV2 = true;

    public bool Disponivel { get; }
    public string? MotivoIndisponivel { get; }

    public ColetorGpu()
    {
        try
        {
            int st = Nvml.Init();
            if (st != Nvml.SUCCESS) { MotivoIndisponivel = $"nvmlInit falhou (código {st})"; return; }
            st = Nvml.DeviceGetCount(out uint n);
            if (st != Nvml.SUCCESS || n == 0) { MotivoIndisponivel = $"nenhuma GPU NVIDIA (código {st}, n={n})"; return; }
            st = Nvml.DeviceGetHandleByIndex(0, out _dispositivo);
            if (st != Nvml.SUCCESS) { MotivoIndisponivel = $"nvmlDeviceGetHandleByIndex falhou (código {st})"; return; }
            var buf = new byte[96];
            if (Nvml.DeviceGetName(_dispositivo, buf, (uint)buf.Length) == Nvml.SUCCESS)
                _nome = Encoding.UTF8.GetString(buf).TrimEnd('\0');
            Disponivel = true;
        }
        catch (DllNotFoundException)
        {
            MotivoIndisponivel = "nvml.dll não encontrada";
        }
    }

    public AmostraGpu? Ler((double? Motor3d, double? MotorMaximo, double? DedicadaMB) windows)
    {
        if (!Disponivel) return null;
        const double MB = 1024 * 1024;

        uint? util = null, utilMem = null, temp = null, clkG = null, clkM = null, fan = null;
        double? vramUsada = null, vramTotal = null, vramReservada = null, energia = null;
        int? pstate = null;
        IReadOnlyList<string> motivos = [];

        if (Nvml.DeviceGetUtilizationRates(_dispositivo, out var u) == Nvml.SUCCESS) { util = u.Gpu; utilMem = u.Memoria; }
        if (Nvml.DeviceGetTemperature(_dispositivo, Nvml.TEMPERATURE_GPU, out uint t) == Nvml.SUCCESS) temp = t;
        // v2 (a mesma do nvidia-smi atual) exclui a reserva do driver; v1 a inclui em "usada".
        var m2 = new Nvml.InfoMemoriaV2 { Versao = Nvml.VersaoInfoMemoriaV2 };
        if (_memoriaV2 && Nvml.DeviceGetMemoryInfoV2(_dispositivo, ref m2) == Nvml.SUCCESS)
        { vramUsada = m2.Usada / MB; vramTotal = m2.Total / MB; vramReservada = m2.Reservada / MB; }
        else
        {
            _memoriaV2 = false;
            if (Nvml.DeviceGetMemoryInfo(_dispositivo, out var m) == Nvml.SUCCESS) { vramUsada = m.Usada / MB; vramTotal = m.Total / MB; }
        }
        if (Nvml.DeviceGetClockInfo(_dispositivo, Nvml.CLOCK_GRAPHICS, out uint cg) == Nvml.SUCCESS) clkG = cg;
        if (Nvml.DeviceGetClockInfo(_dispositivo, Nvml.CLOCK_MEM, out uint cm) == Nvml.SUCCESS) clkM = cm;
        if (Nvml.DeviceGetFanSpeed(_dispositivo, out uint f) == Nvml.SUCCESS) fan = f;
        if (Nvml.DeviceGetPowerUsage(_dispositivo, out uint mw) == Nvml.SUCCESS) energia = mw / 1000.0;
        if (Nvml.DeviceGetPerformanceState(_dispositivo, out int p) == Nvml.SUCCESS) pstate = p;
        if (Nvml.DeviceGetCurrentClocksThrottleReasons(_dispositivo, out ulong r) == Nvml.SUCCESS) motivos = Nvml.DecodificarMotivosReducao(r);

        return new AmostraGpu(_nome, util, utilMem, temp, vramUsada, vramTotal, vramReservada, clkG, clkM, fan, energia, pstate, motivos,
            windows.Motor3d, windows.MotorMaximo, windows.DedicadaMB);
    }

    public void Dispose()
    {
        if (Disponivel) Nvml.Shutdown();
    }
}
