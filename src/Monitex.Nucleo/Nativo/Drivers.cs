using System.Runtime.InteropServices;

namespace Monitex.Nucleo.Nativo;

/// <summary>
/// Mapeia um endereço do kernel (ex.: rotina de DPC vinda do ETW) para o driver (.sys)
/// que o contém, usando a lista de módulos carregados. Requer admin (sem admin o Windows
/// devolve endereços zerados e o mapa fica vazio).
/// </summary>
public sealed partial class MapaDrivers
{
    private (ulong Base, string Nome)[] _modulos = [];
    private DateTime _atualizadoEm = DateTime.MinValue;

    public int Quantidade => _modulos.Length;

    public void AtualizarSeNecessario(TimeSpan intervalo)
    {
        if (DateTime.UtcNow - _atualizadoEm < intervalo) return;
        _atualizadoEm = DateTime.UtcNow;
        var lista = new List<(ulong, string)>();
        var enderecos = new nint[1024];
        if (!EnumDeviceDrivers(enderecos, (uint)(enderecos.Length * nint.Size), out uint necessario)) return;
        int n = (int)Math.Min(necessario / (uint)nint.Size, (uint)enderecos.Length);
        var nome = new char[260];
        for (int i = 0; i < n; i++)
        {
            if (enderecos[i] == 0) continue;
            uint len;
            unsafe { fixed (char* p = nome) len = GetDeviceDriverBaseNameW(enderecos[i], p, (uint)nome.Length); }
            if (len > 0) lista.Add(((ulong)enderecos[i], new string(nome, 0, (int)len)));
        }
        _modulos = lista.OrderBy(x => x.Item1).ToArray();
    }

    /// <summary>Driver cujo endereço-base é o maior ≤ endereço. Null se desconhecido.</summary>
    public string? Resolver(ulong endereco)
    {
        var m = _modulos;
        int lo = 0, hi = m.Length - 1, achado = -1;
        while (lo <= hi)
        {
            int meio = (lo + hi) / 2;
            if (m[meio].Base <= endereco) { achado = meio; lo = meio + 1; }
            else hi = meio - 1;
        }
        return achado >= 0 ? m[achado].Nome : null;
    }

    /// <summary>Para testes: define a tabela diretamente.</summary>
    internal void Definir(IEnumerable<(ulong Base, string Nome)> modulos)
    {
        _modulos = modulos.OrderBy(x => x.Base).ToArray();
        _atualizadoEm = DateTime.UtcNow;
    }

    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDeviceDrivers([Out] nint[] imageBase, uint cb, out uint needed);

    [LibraryImport("psapi.dll", SetLastError = true)]
    private static unsafe partial uint GetDeviceDriverBaseNameW(nint imageBase, char* baseName, uint size);
}
