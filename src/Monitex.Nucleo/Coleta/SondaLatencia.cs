using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Monitex.Nucleo.Coleta;

/// <summary>
/// Sonda de responsividade: uma thread de prioridade NORMAL pede para acordar a cada
/// <see cref="PeriodoMs"/> ms (timer de alta resolução) e mede quanto atrasou.
/// Se o sistema congela (CPU disputada, DPC longo, paginação pesada), o atraso aparece aqui.
/// Isso indica QUE houve um congelamento, não a causa.
/// </summary>
public sealed partial class SondaLatencia : IDisposable
{
    public const int PeriodoMs = 10;

    private readonly Thread _thread;
    private readonly object _trava = new();
    private volatile bool _parar;
    private double _max, _soma; private int _n, _acima50;

    public bool AltaResolucao { get; }

    public SondaLatencia()
    {
        // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION: Windows 10 1803+; não altera a resolução global do timer.
        nint h = CreateWaitableTimerExW(0, null, 0x2, 0x1F0003);
        AltaResolucao = h != 0;
        if (h == 0) h = CreateWaitableTimerExW(0, null, 0, 0x1F0003);
        _thread = new Thread(() => Executar(h)) { IsBackground = true, Name = "Monitex-Sonda", Priority = ThreadPriority.Normal };
        _thread.Start();
    }

    private void Executar(nint timer)
    {
        long prazo = -PeriodoMs * 10_000L; // relativo, em 100 ns
        double esperadoMs = PeriodoMs;
        while (!_parar)
        {
            long t0 = Stopwatch.GetTimestamp();
            SetWaitableTimer(timer, ref prazo, 0, 0, 0, false);
            WaitForSingleObject(timer, 0xFFFFFFFF);
            double atraso = Math.Max(0, Stopwatch.GetElapsedTime(t0).TotalMilliseconds - esperadoMs);
            lock (_trava)
            {
                _n++; _soma += atraso;
                if (atraso > _max) _max = atraso;
                if (atraso > 50) _acima50++;
            }
        }
        CloseHandle(timer);
    }

    public AmostraLatencia Fechar()
    {
        lock (_trava)
        {
            var r = new AmostraLatencia(_max, _n > 0 ? _soma / _n : 0, _acima50, _n);
            _max = _soma = 0; _n = _acima50 = 0;
            return r;
        }
    }

    public void Dispose() => _parar = true;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, ref long dueTime, int period, nint completion, nint arg, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint ms);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);
}
