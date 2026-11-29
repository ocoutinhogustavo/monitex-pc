using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.ServiceProcess;
using Microsoft.Win32;
using Monitex.Config;

namespace Monitex.Configurador;

public sealed record OpcoesInicio(bool ServicoAutomatico = true, bool AgenteNoLogin = true, bool AtalhosAreaDeTrabalho = true);

public sealed record EstadoInstalacao(
    bool Instalado, string StatusServico, bool ServicoRodando, bool ServicoAutomatico, bool AgenteNoLogin, bool AgenteRodando,
    string? VersaoInstalada, string? VersaoPacote, bool PacoteDisponivel, bool PawnIOInstalado, long BytesDados, bool LegadoPresente, bool Administrador, bool AtalhosAreaDeTrabalho);

/// <summary>
/// Instala, atualiza, configura e remove o Monitex PC. Toda alteração no sistema passa por aqui.
/// O que é tocado: serviço "Monitex", %ProgramFiles%\Monitex, %ProgramData%\Monitex, chave Run do usuário,
/// atalhos do menu Iniciar e a entrada em "Aplicativos instalados".
/// </summary>
public static class Instalador
{
    public const string NomeServico = "Monitex";
    public const string NomeExibicao = "Monitex PC";
    private const string ValorRun = "Monitex.Agente";
    private const string ChaveRun = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ChaveDesinstalar = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Monitex";
    private const string NomeLegado = "MonitorPC"; // nome anterior do projeto

    public static Action<string> Log { get; set; } = _ => { };

    public static string PastaInstalacao => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Monitex");
    public static string ExeServico => Path.Combine(PastaInstalacao, "servico", "Monitex.Servico.exe");
    public static string ExeAgente => Path.Combine(PastaInstalacao, "agente", "Monitex.Agente.exe");
    public static string ExeConfigurador => Path.Combine(PastaInstalacao, "configurador", "Monitex.Configurador.exe");
    /// <summary>Área de trabalho do usuário que executa o configurador (o mesmo da chave Run do agente).</summary>
    public static string PastaAreaDeTrabalho => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    private static string AtalhoDesktopPainel => Path.Combine(PastaAreaDeTrabalho, $"{NomeExibicao}.url");
    private static string AtalhoDesktopConfig => Path.Combine(PastaAreaDeTrabalho, $"{NomeExibicao} - Configurações.lnk");
    public static string PastaMenuIniciar => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), NomeExibicao);

    /// <summary>Pasta do pacote baixado (onde está este configurador, com servico\ e agente\ ao lado).</summary>
    public static string PastaPacote => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    public static bool PacoteDisponivel =>
        File.Exists(Path.Combine(PastaPacote, "servico", "Monitex.Servico.exe")) && File.Exists(Path.Combine(PastaPacote, "agente", "Monitex.Agente.exe"));

    public static bool Administrador => Environment.IsPrivilegedProcess;

    // ------------------------------------------------------------------ estado

    public static EstadoInstalacao Estado()
    {
        bool instalado = ServicoExiste(NomeServico);
        string status = "não instalado"; bool rodando = false;
        if (instalado)
        {
            using var sc = new ServiceController(NomeServico);
            rodando = sc.Status == ServiceControllerStatus.Running;
            status = sc.Status switch
            {
                ServiceControllerStatus.Running => "rodando",
                ServiceControllerStatus.Stopped => "parado",
                ServiceControllerStatus.StartPending => "iniciando",
                ServiceControllerStatus.StopPending => "parando",
                var s => s.ToString(),
            };
        }
        int? inicio = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{NomeServico}")?.GetValue("Start") as int?;
        bool agenteLogin = Registry.CurrentUser.OpenSubKey(ChaveRun)?.GetValue(ValorRun) is not null;
        return new EstadoInstalacao(
            instalado, status, rodando, inicio == 2, agenteLogin,
            Process.GetProcessesByName("Monitex.Agente").Length > 0,
            Versao(ExeServico), Versao(Path.Combine(PastaPacote, "servico", "Monitex.Servico.exe")), PacoteDisponivel,
            Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO") is not null,
            TamanhoPasta(Configuracao.PastaDados),
            ServicoExiste(NomeLegado) || Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), NomeLegado)),
            Administrador,
            File.Exists(AtalhoDesktopPainel));
    }

    // ------------------------------------------------------------------ instalar / atualizar

    public static void Instalar(OpcoesInicio opcoes)
    {
        ExigirAdmin();
        if (!PacoteDisponivel) throw new InvalidOperationException("Pacote incompleto: rode o configurador a partir da pasta extraída do .zip (com as pastas servico e agente ao lado).");

        RemoverLegado();

        if (ServicoExiste(NomeServico)) { Log("parando o serviço..."); PararServico(); }
        EncerrarAgentes();

        Log($"copiando arquivos para {PastaInstalacao}...");
        CopiarPasta(Path.Combine(PastaPacote, "servico"), Path.Combine(PastaInstalacao, "servico"));
        CopiarPasta(Path.Combine(PastaPacote, "agente"), Path.Combine(PastaInstalacao, "agente"));
        string destinoConfigurador = Path.Combine(PastaInstalacao, "configurador");
        if (!string.Equals(Path.GetFullPath(PastaPacote), Path.GetFullPath(destinoConfigurador), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(destinoConfigurador);
            foreach (var f in Directory.GetFiles(PastaPacote)) File.Copy(f, Path.Combine(destinoConfigurador, Path.GetFileName(f)), overwrite: true);
        }

        var (cfg, _) = Configuracao.Carregar();
        if (!File.Exists(Configuracao.CaminhoPadrao)) { cfg.Salvar(); Log("configuração padrão criada"); }

        string bin = $"\"{ExeServico}\"";
        string inicio = opcoes.ServicoAutomatico ? "auto" : "demand";
        if (ServicoExiste(NomeServico))
            Sc($"config {NomeServico} binPath= {Aspas(bin)} start= {inicio}");
        else
            Sc($"create {NomeServico} binPath= {Aspas(bin)} start= {inicio} obj= LocalSystem DisplayName= {Aspas(NomeExibicao + " - coletor de desempenho")}");
        Sc($"description {NomeServico} {Aspas("Coleta métricas de desempenho, detecta engasgos e serve o painel em http://localhost (Monitex PC).")}");
        Sc($"failure {NomeServico} reset= 86400 actions= restart/60000/restart/60000//"); // reinicia se cair (até 2x/dia)

        DefinirAgenteNoLogin(opcoes.AgenteNoLogin);
        CriarAtalhos(cfg.Porta, opcoes.AtalhosAreaDeTrabalho);
        RegistrarDesinstalacao();

        Log("iniciando o serviço...");
        IniciarServico();
        if (opcoes.AgenteNoLogin) IniciarAgenteComoUsuario();
        Log($"instalado. Painel: http://localhost:{cfg.Porta}/");
    }

    // ------------------------------------------------------------------ aplicar configuração

    /// <summary>Salva a configuração, ajusta o início automático e reinicia o serviço para valer.</summary>
    public static void Aplicar(Configuracao cfg, OpcoesInicio opcoes)
    {
        ExigirAdmin();
        var erros = cfg.Validar();
        if (erros.Count > 0) throw new InvalidOperationException(string.Join("\n", erros));

        var (atual, _) = Configuracao.Carregar();
        if (cfg.Porta != atual.Porta && PortaOcupada(cfg.Porta))
            throw new InvalidOperationException($"A porta {cfg.Porta} já está em uso por outro programa. Escolha outra.");

        cfg.Salvar();
        Log("configuração salva");
        if (!ServicoExiste(NomeServico)) return; // ainda não instalado: vale na instalação

        Sc($"config {NomeServico} start= {(opcoes.ServicoAutomatico ? "auto" : "demand")}");
        DefinirAgenteNoLogin(opcoes.AgenteNoLogin);
        CriarAtalhos(cfg.Porta, opcoes.AtalhosAreaDeTrabalho);

        Log("reiniciando o serviço para aplicar...");
        PararServico();
        IniciarServico();
        // O agente recarrega porta/atalho sozinho ao ver o config.json mudar.
        if (opcoes.AgenteNoLogin && Process.GetProcessesByName("Monitex.Agente").Length == 0) IniciarAgenteComoUsuario();
    }

    // ------------------------------------------------------------------ desinstalar

    public static void Desinstalar(bool apagarDados)
    {
        ExigirAdmin();
        if (ServicoExiste(NomeServico))
        {
            Log("removendo o serviço...");
            PararServico();
            Sc($"delete {NomeServico}");
        }
        EncerrarAgentes();
        DefinirAgenteNoLogin(false);
        if (Directory.Exists(PastaMenuIniciar)) Directory.Delete(PastaMenuIniciar, true);
        RemoverAtalhosAreaDeTrabalho();
        Registry.LocalMachine.DeleteSubKeyTree(ChaveDesinstalar, throwOnMissingSubKey: false);

        if (apagarDados && Directory.Exists(Configuracao.PastaDados))
        {
            Log($"apagando dados em {Configuracao.PastaDados}...");
            Directory.Delete(Configuracao.PastaDados, true);
        }

        if (Directory.Exists(PastaInstalacao))
        {
            bool rodandoDeLa = PastaPacote.StartsWith(PastaInstalacao, StringComparison.OrdinalIgnoreCase);
            if (rodandoDeLa)
            {
                // Não dá para apagar o próprio executável em uso: agenda a remoção para depois que fecharmos.
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{PastaInstalacao}\"")
                    { CreateNoWindow = true, UseShellExecute = false });
                Log($"{PastaInstalacao} será removida ao fechar o configurador");
            }
            else { Directory.Delete(PastaInstalacao, true); Log($"removido {PastaInstalacao}"); }
        }
        Log(apagarDados ? "desinstalado (dados apagados)" : $"desinstalado (dados mantidos em {Configuracao.PastaDados})");
    }

    // ------------------------------------------------------------------ serviço / agente

    public static void IniciarServico()
    {
        using var sc = new ServiceController(NomeServico);
        if (sc.Status != ServiceControllerStatus.Running) { sc.Start(); sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30)); }
    }

    public static void PararServico()
    {
        using var sc = new ServiceController(NomeServico);
        if (sc.Status != ServiceControllerStatus.Stopped) { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45)); }
    }

    /// <summary>
    /// Abre o agente SEM privilégios de administrador (este processo é elevado): pedir ao
    /// explorer.exe para abrir o arquivo faz o agente rodar como o usuário da área de trabalho.
    /// </summary>
    public static void IniciarAgenteComoUsuario()
    {
        if (!File.Exists(ExeAgente) || Process.GetProcessesByName("Monitex.Agente").Length > 0) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ExeAgente}\"") { UseShellExecute = false });
        Log("agente iniciado");
    }

    public static void AbrirPainel(int porta) => Process.Start(new ProcessStartInfo($"http://localhost:{porta}/") { UseShellExecute = true });

    /// <summary>Instala o driver de sensores PawnIO pelo winget (baixa do repositório oficial do autor).</summary>
    public static (bool Ok, string Saida) InstalarPawnIO()
    {
        var (codigo, saida) = Executar("winget", "install --id namazso.PawnIO --source winget --accept-package-agreements --accept-source-agreements --silent");
        return (codigo == 0, saida);
    }

    // ------------------------------------------------------------------ auxiliares

    private static void RemoverLegado()
    {
        string pastaLegada = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), NomeLegado);
        if (!ServicoExiste(NomeLegado) && !Directory.Exists(pastaLegada)) return;
        Log("removendo a instalação anterior (MonitorPC)...");
        if (ServicoExiste(NomeLegado))
        {
            using (var sc = new ServiceController(NomeLegado))
                if (sc.Status != ServiceControllerStatus.Stopped) { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45)); }
            Sc($"delete {NomeLegado}");
        }
        foreach (var p in Process.GetProcessesByName("MonitorPC.Agente")) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
        using (var run = Registry.CurrentUser.OpenSubKey(ChaveRun, writable: true)) run?.DeleteValue("MonitorPC.Agente", throwOnMissingValue: false);
        if (Directory.Exists(pastaLegada)) Directory.Delete(pastaLegada, true);

        // Migra o banco (se o novo ainda não existir); o restante da pasta antiga é removido.
        string dadosLegados = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), NomeLegado);
        if (Directory.Exists(dadosLegados))
        {
            Directory.CreateDirectory(Configuracao.PastaDados);
            string novo = Path.Combine(Configuracao.PastaDados, "monitex.db");
            if (!File.Exists(novo))
                foreach (var sufixo in new[] { "", "-wal", "-shm" })
                {
                    string antigo = Path.Combine(dadosLegados, "monitorpc.db" + sufixo);
                    if (File.Exists(antigo)) File.Move(antigo, novo + sufixo);
                }
            Directory.Delete(dadosLegados, true);
            Log("dados da instalação anterior migrados");
        }
    }

    private static void DefinirAgenteNoLogin(bool ligado)
    {
        using var run = Registry.CurrentUser.CreateSubKey(ChaveRun, writable: true);
        if (ligado) run.SetValue(ValorRun, $"\"{ExeAgente}\"");
        else run.DeleteValue(ValorRun, throwOnMissingValue: false);
    }

    private static void EncerrarAgentes()
    {
        foreach (var p in Process.GetProcessesByName("Monitex.Agente")) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
    }

    private static void CriarAtalhos(int porta, bool areaDeTrabalho)
    {
        Directory.CreateDirectory(PastaMenuIniciar);
        CriarAtalhoPainel(Path.Combine(PastaMenuIniciar, $"{NomeExibicao} - Painel.url"), porta);
        CriarAtalhoConfigurador(Path.Combine(PastaMenuIniciar, $"{NomeExibicao} - Configurações.lnk"));
        if (areaDeTrabalho)
        {
            CriarAtalhoPainel(AtalhoDesktopPainel, porta);
            CriarAtalhoConfigurador(AtalhoDesktopConfig);
            Log("atalhos criados na área de trabalho");
        }
        else RemoverAtalhosAreaDeTrabalho();
    }

    private static void RemoverAtalhosAreaDeTrabalho()
    {
        foreach (var a in new[] { AtalhoDesktopPainel, AtalhoDesktopConfig })
            if (File.Exists(a)) { File.Delete(a); Log($"removido atalho {Path.GetFileName(a)}"); }
    }

    /// <summary>Atalho para o painel no navegador, com a logo (ícone do agente).</summary>
    private static void CriarAtalhoPainel(string caminho, int porta) =>
        File.WriteAllText(caminho, $"[InternetShortcut]\r\nURL=http://localhost:{porta}/\r\nIconFile={ExeAgente}\r\nIconIndex=0\r\n");

    private static void CriarAtalhoConfigurador(string caminho)
    {
        try
        {
            // .lnk via WScript.Shell (COM). Se falhar, o configurador continua acessível pela pasta de instalação.
            var tipo = Type.GetTypeFromProgID("WScript.Shell")!;
            dynamic shell = Activator.CreateInstance(tipo)!;
            dynamic lnk = shell.CreateShortcut(caminho);
            lnk.TargetPath = ExeConfigurador;
            lnk.WorkingDirectory = Path.GetDirectoryName(ExeConfigurador);
            lnk.Description = "Instalar, configurar ou remover o Monitex PC";
            lnk.Save();
        }
        catch (Exception e) { Log($"aviso: atalho {Path.GetFileName(caminho)} não criado: {e.Message}"); }
    }

    private static void RegistrarDesinstalacao()
    {
        using var k = Registry.LocalMachine.CreateSubKey(ChaveDesinstalar, writable: true);
        k.SetValue("DisplayName", NomeExibicao);
        k.SetValue("DisplayVersion", Versao(ExeServico) ?? "?");
        k.SetValue("Publisher", "Monitex");
        k.SetValue("InstallLocation", PastaInstalacao);
        k.SetValue("DisplayIcon", ExeConfigurador);
        k.SetValue("UninstallString", $"\"{ExeConfigurador}\" --desinstalar --interativo");
        k.SetValue("ModifyPath", $"\"{ExeConfigurador}\"");
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        k.SetValue("EstimatedSize", (int)(TamanhoPasta(PastaInstalacao) / 1024), RegistryValueKind.DWord);
    }

    private static void CopiarPasta(string origem, string destino)
    {
        if (Directory.Exists(destino)) Directory.Delete(destino, true); // remove arquivos de versões antigas
        foreach (var dir in Directory.GetDirectories(origem, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destino, Path.GetRelativePath(origem, dir)));
        Directory.CreateDirectory(destino);
        foreach (var f in Directory.GetFiles(origem, "*", SearchOption.AllDirectories))
            File.Copy(f, Path.Combine(destino, Path.GetRelativePath(origem, f)), overwrite: true);
    }

    public static bool PortaOcupada(int porta)
    {
        try { var l = new TcpListener(IPAddress.Loopback, porta); l.Start(); l.Stop(); return false; }
        catch (SocketException) { return true; }
    }

    private static bool ServicoExiste(string nome) => ServiceController.GetServices().Any(s => s.ServiceName.Equals(nome, StringComparison.OrdinalIgnoreCase));

    private static string? Versao(string exe) => File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0] : null;

    private static long TamanhoPasta(string pasta) =>
        Directory.Exists(pasta) ? new DirectoryInfo(pasta).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => { try { return f.Length; } catch { return 0L; } }) : 0;

    private static string Aspas(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    private static void Sc(string argumentos)
    {
        var (codigo, saida) = Executar("sc.exe", argumentos);
        if (codigo != 0) throw new InvalidOperationException($"sc.exe {argumentos.Split(' ')[0]} falhou ({codigo}): {saida.Trim()}");
    }

    private static (int Codigo, string Saida) Executar(string exe, string argumentos)
    {
        var psi = new ProcessStartInfo(exe, argumentos) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        string saida = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, saida);
    }

    private static void ExigirAdmin()
    {
        if (!Administrador) throw new UnauthorizedAccessException("Esta operação exige administrador.");
    }
}
