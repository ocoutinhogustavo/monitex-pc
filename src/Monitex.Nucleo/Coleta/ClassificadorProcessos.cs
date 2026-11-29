using Monitex.Nucleo.Nativo;

namespace Monitex.Nucleo.Coleta;

/// <summary>
/// Identifica o papel dos processos de navegadores Chromium (Chrome/Edge/Brave...) pela
/// linha de comando (--type=...). A linha de comando é lida uma vez por processo (cache).
/// </summary>
public sealed class ClassificadorProcessos
{
    private static readonly HashSet<string> Navegadores = new(StringComparer.OrdinalIgnoreCase)
        { "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "vivaldi.exe" };

    private readonly Dictionary<int, (string Nome, string? Tipo)> _cache = new();
    private readonly Func<int, string?> _lerLinhaComando;

    public ClassificadorProcessos(Func<int, string?>? lerLinhaComando = null) =>
        _lerLinhaComando = lerLinhaComando ?? LinhaComando.Ler;

    public List<AmostraProcesso> Classificar(List<AmostraProcesso> processos)
    {
        var vivos = new HashSet<int>();
        for (int i = 0; i < processos.Count; i++)
        {
            var p = processos[i];
            vivos.Add(p.Pid);
            if (!Navegadores.Contains(p.Nome)) continue;
            if (!_cache.TryGetValue(p.Pid, out var c) || c.Nome != p.Nome)
            {
                c = (p.Nome, TipoPelaLinhaComando(_lerLinhaComando(p.Pid)));
                _cache[p.Pid] = c;
            }
            processos[i] = p with { Tipo = c.Tipo };
        }
        foreach (var pid in _cache.Keys.Where(k => !vivos.Contains(k)).ToList()) _cache.Remove(pid);
        return processos;
    }

    /// <summary>Traduz a linha de comando do Chromium para um tipo legível. Null se ilegível.</summary>
    public static string? TipoPelaLinhaComando(string? linha)
    {
        if (linha is null) return null;
        string? tipo = Valor(linha, "--type=");
        if (tipo is null) return "navegador (principal)";
        return tipo switch
        {
            "renderer" when linha.Contains("--extension-process", StringComparison.Ordinal) => "extensão",
            "renderer" => "aba/renderer",
            "gpu-process" => "processo de GPU",
            "utility" => Valor(linha, "--utility-sub-type=") is { } sub ? $"utilitário ({Simplificar(sub)})" : "utilitário",
            "crashpad-handler" => "relatório de falhas",
            "broker" => "broker",
            _ => tipo,
        };
    }

    private static string? Valor(string linha, string chave)
    {
        int i = linha.IndexOf(chave, StringComparison.Ordinal);
        if (i < 0) return null;
        i += chave.Length;
        int fim = i;
        while (fim < linha.Length && linha[fim] != ' ' && linha[fim] != '"') fim++;
        return linha[i..fim];
    }

    // "network.mojom.NetworkService" -> "NetworkService"
    private static string Simplificar(string sub) => sub.Contains('.') ? sub[(sub.LastIndexOf('.') + 1)..] : sub;
}
