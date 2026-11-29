namespace Monitex.Nucleo;

/// <summary>Log em arquivo texto simples, com rotação por tamanho. Sem dependências.</summary>
public static class Log
{
    private static readonly object Trava = new();
    private static string? _caminho;
    private const long TamanhoMaximo = 5 * 1024 * 1024;

    public static void Configurar(string caminho)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
        _caminho = caminho;
    }

    public static void Info(string msg) => Escrever("INFO", msg);
    public static void Aviso(string msg) => Escrever("AVISO", msg);
    public static void Erro(string msg, Exception? e = null) => Escrever("ERRO", e is null ? msg : $"{msg}: {e}");

    private static void Escrever(string nivel, string msg)
    {
        string linha = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{nivel}] {msg}";
        if (_caminho is null) { Console.Error.WriteLine(linha); return; }
        lock (Trava)
        {
            try
            {
                var fi = new FileInfo(_caminho);
                if (fi.Exists && fi.Length > TamanhoMaximo) File.Move(_caminho, _caminho + ".1", overwrite: true);
                File.AppendAllText(_caminho, linha + Environment.NewLine);
            }
            catch { /* log nunca derruba o monitor */ }
        }
    }
}
