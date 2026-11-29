// Monitex - Etapa 1: prova de coleta.
//
// Uso:
//   Monitex.Coletor                          painel ao vivo no console (1 amostra/s)
//   Monitex.Coletor --csv saida.csv [--segundos N] [--intervalo ms]
//                                              grava CSV sem painel (para validação)

using Monitex.Nucleo.Coleta;
using Monitex.Coletor.Saida;

string? csv = null;
int segundos = 0;          // 0 = até Ctrl+C
int intervaloMs = 1000;
int topN = 12;
string? dumpProcessos = null; // grava um instantâneo de todos os processos e sai (validação)
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--csv": csv = args[++i]; break;
        case "--segundos": segundos = int.Parse(args[++i]); break;
        case "--intervalo": intervaloMs = int.Parse(args[++i]); break;
        case "--top": topN = int.Parse(args[++i]); break;
        case "--dump-processos": dumpProcessos = args[++i]; break;
        default: Console.Error.WriteLine($"Argumento desconhecido: {args[i]}"); return 2;
    }
}

Console.OutputEncoding = System.Text.Encoding.UTF8;
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

using var coletor = new Coletor();
foreach (var f in coletor.FalhasPdh) Console.Error.WriteLine($"[aviso] contador indisponível: {f}");
if (coletor.MotivoGpuIndisponivel is { } motivo) Console.Error.WriteLine($"[aviso] GPU: {motivo}");

if (dumpProcessos is not null)
{
    Thread.Sleep(1000);
    var amostra = coletor.Coletar();
    var ci = System.Globalization.CultureInfo.InvariantCulture;
    File.WriteAllLines(dumpProcessos, amostra.Processos
        .Select(p => string.Join(';', p.Pid, p.Nome, p.CpuPct.ToString("0.###", ci), p.MemoriaPrivadaMB.ToString("0.###", ci),
                                 p.WorkingSetMB.ToString("0.###", ci), p.CommitPrivadoMB.ToString("0.###", ci), p.Threads, p.Handles))
        .Prepend("pid;nome;cpu;mem_priv_mb;ws_mb;commit_mb;threads;handles"));
    return 0;
}

using var gravador = csv is null ? null : new GravadorCsv(csv);
int meuPid = Environment.ProcessId;
using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervaloMs));
var fim = segundos > 0 ? DateTime.Now.AddSeconds(segundos) : DateTime.MaxValue;

if (gravador is null && !Console.IsOutputRedirected) Console.Clear();
try
{
    while (await timer.WaitForNextTickAsync(cts.Token) && DateTime.Now < fim)
    {
        var a = coletor.Coletar();
        var proprio = a.Processos.FirstOrDefault(p => p.Pid == meuPid);
        if (gravador is not null)
        {
            gravador.Gravar(a, proprio);
            continue;
        }
        string texto = Painel.Montar(a, proprio, topN);
        if (Console.IsOutputRedirected) { Console.WriteLine(texto); continue; }
        Console.SetCursorPosition(0, 0);
        int largura = Math.Max(Console.WindowWidth - 1, 40);
        foreach (var linha in texto.Split(Environment.NewLine))
            Console.WriteLine(linha.Length > largura ? linha[..largura] : linha.PadRight(largura));
    }
}
catch (OperationCanceledException) { }
return 0;
