// Monitex.Servico: coletor + detector + interface web local.
//
//   Monitex.Servico.exe                     (iniciado pelo Gerenciador de Serviços do Windows)
//   Monitex.Servico.exe --console [--dados <pasta>] [--porta <n>]
//   Configuração: <pasta de dados>\config.json (editada pelo Monitex.Configurador). --porta tem prioridade.
//                                             mesmo funcionamento, no terminal (Ctrl+C para sair).
//                                             Sem admin: sensores e ETW ficam indisponíveis (informado na interface).

using System.ServiceProcess;
using Monitex.Nucleo;
using Monitex.Servico;

var opcoes = Opcoes.Ler(args);
if (opcoes is null) return 2;

Log.Configurar(Path.Combine(opcoes.PastaDados, "logs", "monitex.log"));
if (opcoes.ErroConfig is not null) Log.Aviso(opcoes.ErroConfig);

if (!opcoes.Console)
{
    ServiceBase.Run(new ServicoMonitor(opcoes));
    return 0;
}

Console.OutputEncoding = System.Text.Encoding.UTF8;
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
using (var app = Aplicacao.Iniciar(opcoes))
{
    Console.WriteLine($"Monitex rodando. Interface: http://localhost:{opcoes.Porta}/   Dados: {opcoes.PastaDados}");
    Console.WriteLine($"Administrador: {(Environment.IsPrivilegedProcess ? "sim" : "não (sensores e ETW indisponíveis)")}   Ctrl+C para sair.");
    foreach (var f in app.Motor.Fontes) Console.WriteLine($"  [{(f.Ativa ? "ok" : "--")}] {f.Nome}{(f.Observacao is null ? "" : $": {f.Observacao}")}");
    while (!cts.IsCancellationRequested)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(10), cts.Token); } catch (OperationCanceledException) { break; }
        if (app.Motor.Consumo is { } c)
            Console.WriteLine($"{DateTime.Now:HH:mm:ss}  monitor: CPU {c.CpuPct:F2}%  memória {c.MemoriaPrivadaMB:F1} MB  coleta {c.ColetaMs:F1} ms  eventos em andamento: {app.Motor.EventosAbertos().Count}");
    }
    Console.WriteLine("Encerrando (gravando dados pendentes)...");
}
return 0;

namespace Monitex.Servico
{
    public sealed record Opcoes(bool Console, string PastaDados, int Porta, string PastaWeb, Monitex.Config.Configuracao Config, string? ErroConfig)
    {
        public static string PastaPadrao => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Monitex");

        public static Opcoes? Ler(string[] args)
        {
            bool console = false; string dados = PastaPadrao; int? porta = null;
            string web = Path.Combine(AppContext.BaseDirectory, "web");
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--console": console = true; break;
                    case "--dados" when i + 1 < args.Length: dados = Path.GetFullPath(args[++i]); break;
                    case "--porta" when i + 1 < args.Length && int.TryParse(args[i + 1], out int p): porta = p; i++; break;
                    case "--web" when i + 1 < args.Length: web = Path.GetFullPath(args[++i]); break;
                    default: System.Console.Error.WriteLine($"Argumento inválido: {args[i]}"); return null;
                }
            }
            var (cfg, erro) = Monitex.Config.Configuracao.Carregar(Path.Combine(dados, "config.json"));
            return new Opcoes(console, dados, porta ?? cfg.Porta, web, cfg, erro);
        }
    }

    /// <summary>Motor + servidor HTTP, com o mesmo ciclo de vida no console e no serviço.</summary>
    public sealed class Aplicacao : IDisposable
    {
        public Motor Motor { get; }
        private readonly Monitex.Nucleo.Servidor.ServidorHttp _http;

        private Aplicacao(Motor motor, Monitex.Nucleo.Servidor.ServidorHttp http) { Motor = motor; _http = http; }

        public static Aplicacao Iniciar(Opcoes o)
        {
            Log.Info($"iniciando (admin={Environment.IsPrivilegedProcess}, dados={o.PastaDados}, porta={o.Porta})");
            var c = o.Config;
            var l = c.Limiares;
            var motor = new Motor(new ConfigMotor(
                o.PastaDados,
                Coleta: new Monitex.Nucleo.Coleta.OpcoesColetor(Sensores: c.Sensores, Etw: c.Etw),
                Limiares: new Monitex.Nucleo.Analise.LimiaresDeteccao
                {
                    AtrasoSistemaMs = l.AtrasoSistemaMs, CpuPct = l.CpuPct, MemoriaDisponivelPctMin = l.MemoriaDisponivelPctMin,
                    DiscoLatenciaMs = l.DiscoLatenciaMs, DpcMs = l.DpcMs, VramPct = l.VramPct, CpuTemperaturaC = l.CpuTemperaturaC,
                },
                Retencao: new Monitex.Nucleo.Armazenamento.PoliticaRetencao(c.DiasDetalhado, c.DiasResumo),
                Atalho: c.Atalho));
            Log.Info($"configuração: retenção {c.DiasDetalhado}/{c.DiasResumo} dias, sensores={c.Sensores}, etw={c.Etw}, atalho={c.Atalho}");
            var http = new Monitex.Nucleo.Servidor.ServidorHttp(motor, o.Porta, o.PastaWeb);
            motor.Iniciar();
            http.Iniciar();
            return new Aplicacao(motor, http);
        }

        public void Dispose()
        {
            _http.Dispose();
            Motor.Dispose();
            Log.Info("encerrado");
        }
    }

    public sealed class ServicoMonitor : ServiceBase
    {
        private readonly Opcoes opcoes;
        private Aplicacao? _app;

        public ServicoMonitor(Opcoes o)
        {
            opcoes = o;
            ServiceName = "Monitex";
            CanShutdown = true; // necessário para OnShutdown gravar os dados pendentes ao desligar o PC
            CanStop = true;
        }

        protected override void OnStart(string[] args)
        {
            // Inicia em segundo plano: abrir sensores pode levar alguns segundos e o SCM espera no máximo 30 s.
            Task.Run(() =>
            {
                try { _app = Aplicacao.Iniciar(opcoes); }
                catch (Exception e) { Log.Erro("falha ao iniciar", e); Stop(); }
            });
        }

        protected override void OnStop()
        {
            RequestAdditionalTime(30_000);
            _app?.Dispose();
        }

        protected override void OnShutdown() => OnStop();
    }
}
