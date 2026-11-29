// Monitex.Configurador: instala, atualiza, configura e remove o Monitex PC.
//
// Sem argumentos: abre a janela (pede administrador).
// Linha de comando (para automação e testes):
//   --instalar [--sem-servico-automatico] [--sem-agente] [--sem-atalhos]
//   --desinstalar [--apagar-dados] [--interativo]
//   --aplicar                      reaplica o config.json atual (reinicia o serviço)
//   --estado                       imprime a situação (não exige administrador)
//   --captura <arquivo.png> [--aba N]   desenha a janela num PNG sem exibi-la (não exige administrador)
//   --log <arquivo>                grava a saída também num arquivo

using System.Diagnostics;
using System.Text.Json;
using Monitex.Configurador;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? log = Valor(args, "--log");
        Instalador.Log = msg =>
        {
            string linha = $"{DateTime.Now:HH:mm:ss} {msg}";
            Console.WriteLine(linha);
            if (log is not null) File.AppendAllText(log, linha + Environment.NewLine);
        };

        try
        {
            if (args.Contains("--estado"))
            {
                Instalador.Log(JsonSerializer.Serialize(Instalador.Estado(), new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            if (Valor(args, "--captura") is { } png)
            {
                ApplicationConfiguration.Initialize();
                // Controles só são criados quando a janela é exibida: mostra fora da área visível.
                using var j = new JanelaPrincipal { StartPosition = FormStartPosition.Manual, Location = new Point(-5000, -5000), ShowInTaskbar = false };
                j.Show();
                if (int.TryParse(Valor(args, "--aba"), out int aba)) j.SelecionarAba(aba);
                for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(30); }
                using var bmp = new Bitmap(j.Width, j.Height);
                j.DrawToBitmap(bmp, new Rectangle(Point.Empty, j.Size));
                bmp.Save(png);
                return 0;
            }

            // Tudo daqui em diante altera o sistema: precisa de administrador.
            if (!Instalador.Administrador) return Elevar(args);

            if (args.Contains("--instalar"))
            {
                Instalador.Instalar(new OpcoesInicio(!args.Contains("--sem-servico-automatico"), !args.Contains("--sem-agente"), !args.Contains("--sem-atalhos")));
                return 0;
            }
            if (args.Contains("--desinstalar"))
            {
                bool apagar = args.Contains("--apagar-dados");
                if (args.Contains("--interativo"))
                {
                    ApplicationConfiguration.Initialize();
                    var r = MessageBox.Show("Remover o Monitex PC deste computador?\n\nSim: remove o programa e MANTÉM o histórico.\nNão: remove o programa e APAGA o histórico.\nCancelar: não faz nada.",
                        "Desinstalar Monitex PC", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (r == DialogResult.Cancel) return 1;
                    apagar = r == DialogResult.No;
                }
                Instalador.Desinstalar(apagar);
                return 0;
            }
            if (args.Contains("--aplicar"))
            {
                var (cfg, erro) = Monitex.Config.Configuracao.Carregar();
                if (erro is not null) throw new InvalidOperationException(erro);
                var e = Instalador.Estado();
                Instalador.Aplicar(cfg, new OpcoesInicio(e.ServicoAutomatico, e.AgenteNoLogin, e.AtalhosAreaDeTrabalho));
                return 0;
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new JanelaPrincipal());
            return 0;
        }
        catch (Exception e)
        {
            Instalador.Log("ERRO: " + e.Message);
            if (args.Length == 0 || args.Contains("--interativo")) MessageBox.Show(e.Message, "Monitex PC", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>Reabre este programa como administrador (UAC) com os mesmos argumentos.</summary>
    private static int Elevar(string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            if (args.Length == 0) return 0; // modo janela: não precisa esperar
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            const string msg = "O Monitex PC precisa de permissão de administrador para instalar ou alterar configurações do sistema.";
            Instalador.Log(msg);
            if (args.Length == 0) { ApplicationConfiguration.Initialize(); MessageBox.Show(msg, "Monitex PC", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            return 1;
        }
    }

    private static string? Valor(string[] args, string nome)
    {
        int i = Array.IndexOf(args, nome);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
