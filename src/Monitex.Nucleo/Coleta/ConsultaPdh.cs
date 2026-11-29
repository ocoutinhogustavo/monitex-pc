using System.Runtime.InteropServices;
using Monitex.Nucleo.Nativo;

namespace Monitex.Nucleo.Coleta;

/// <summary>
/// Agrupa vários contadores PDH numa única consulta (uma coleta por amostra).
/// Contadores de taxa (por segundo, %) precisam de duas coletas para ter valor válido.
/// </summary>
public sealed class ConsultaPdh : IDisposable
{
    private readonly nint _consulta;
    private readonly Dictionary<string, nint> _contadores = new();
    private nint _buffer;
    private uint _tamanhoBuffer;

    public List<string> Falhas { get; } = new();

    public ConsultaPdh()
    {
        uint st = Pdh.PdhOpenQuery(null, 0, out _consulta);
        if (st != Pdh.ERROR_SUCCESS)
            throw new InvalidOperationException($"PdhOpenQuery falhou: 0x{st:X8}");
    }

    /// <summary>Adiciona um contador pelo caminho em inglês. Falhas ficam registradas, não lançam.</summary>
    public bool Adicionar(string chave, string caminhoIngles)
    {
        uint st = Pdh.PdhAddEnglishCounter(_consulta, caminhoIngles, 0, out nint contador);
        if (st != Pdh.ERROR_SUCCESS)
        {
            Falhas.Add($"{caminhoIngles} -> 0x{st:X8}");
            return false;
        }
        _contadores[chave] = contador;
        return true;
    }

    public void Coletar() => Pdh.PdhCollectQueryData(_consulta);

    /// <summary>Lê todas as instâncias válidas do contador. Instâncias sem dado válido são omitidas.</summary>
    public List<(string Instancia, double Valor)> Ler(string chave)
    {
        var resultado = new List<(string, double)>();
        if (!_contadores.TryGetValue(chave, out nint contador))
            return resultado;

        const uint formato = Pdh.PDH_FMT_DOUBLE | Pdh.PDH_FMT_NOCAP100;
        uint quantidade = 0;
        uint st = 0;
        for (int tentativa = 0; tentativa < 3; tentativa++)
        {
            uint tamanho = _tamanhoBuffer;
            st = Pdh.PdhGetFormattedCounterArray(contador, formato, ref tamanho, out quantidade, _buffer);
            if (st != Pdh.PDH_MORE_DATA)
                break;
            // Buffer pequeno (número de instâncias cresceu): realoca com folga.
            if (_buffer != 0) Marshal.FreeHGlobal(_buffer);
            _tamanhoBuffer = tamanho + 4096;
            _buffer = Marshal.AllocHGlobal((int)_tamanhoBuffer);
        }
        if (st != Pdh.ERROR_SUCCESS)
            return resultado;

        int tamanhoItem = Marshal.SizeOf<Pdh.ItemValor>();
        for (int i = 0; i < quantidade; i++)
        {
            var item = Marshal.PtrToStructure<Pdh.ItemValor>(_buffer + i * tamanhoItem);
            if (item.CStatus is Pdh.PDH_CSTATUS_VALID_DATA or Pdh.PDH_CSTATUS_NEW_DATA)
                resultado.Add((Marshal.PtrToStringUni(item.Nome) ?? "", item.Valor));
        }
        return resultado;
    }

    /// <summary>Lê um contador de instância única (ou uma instância específica). Null se indisponível.</summary>
    public double? LerUnico(string chave, string? instancia = null)
    {
        foreach (var (inst, valor) in Ler(chave))
            if (instancia is null || inst == instancia)
                return valor;
        return null;
    }

    public void Dispose()
    {
        Pdh.PdhCloseQuery(_consulta);
        if (_buffer != 0) Marshal.FreeHGlobal(_buffer);
        _buffer = 0;
    }
}
