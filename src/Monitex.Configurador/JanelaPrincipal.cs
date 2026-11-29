using Monitex.Config;

namespace Monitex.Configurador;

/// <summary>Janela do configurador: instalação, histórico, inicialização, painel/atalho e detecção.</summary>
public sealed class JanelaPrincipal : Form
{
    // Medido (Windows 10, 12 threads, ~240 processos): ~84 MB por dia de dados detalhados, já com
    // números arredondados e o detalhe por núcleo/disco a cada 5 s. Antes dessas otimizações: ~155 MB/dia.
    public static double MbPorDiaDetalhe { get; set; } = 85;
    private const double MbPorDiaResumo = 1.2;

    private readonly TabControl _abas = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0) };

    // Instalação
    private readonly Label _lblServico = Rotulo(), _lblVersao = Rotulo(), _lblAgente = Rotulo(), _lblSensores = Rotulo(), _lblDados = Rotulo(), _lblAviso = Rotulo();
    private readonly Button _btnInstalar = Botao("Instalar"), _btnDesinstalar = Botao("Desinstalar..."), _btnServico = Botao("Parar serviço"),
        _btnPainel = Botao("Abrir painel"), _btnPawnIO = Botao("Instalar driver de sensores (PawnIO)...");

    // Histórico
    private readonly NumericUpDown _diasDetalhe = Numero(1, 90, 0), _diasResumo = Numero(1, 3650, 0);
    private readonly Label _lblEstimativa = Rotulo();

    // Inicialização
    private readonly CheckBox _chkServico = Caixa("Iniciar a coleta junto com o Windows (serviço)"),
        _chkAgente = Caixa("Mostrar o ícone na bandeja ao entrar no Windows (agente: atalho e janelas travadas)");

    // Painel e atalho
    private readonly NumericUpDown _porta = Numero(1024, 65535, 0);
    private readonly CheckBox _chkCtrl = Caixa("Ctrl"), _chkAlt = Caixa("Alt"), _chkShift = Caixa("Shift"), _chkWin = Caixa("Win");
    private readonly ComboBox _tecla = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };

    // Detecção
    private readonly CheckBox _chkSensores = Caixa("Sensores de temperatura, clock e ventoinhas (LibreHardwareMonitor + driver PawnIO)"),
        _chkEtw = Caixa("Eventos do kernel (ETW): demora de drivers (DPC) e latência por operação de disco");
    private readonly NumericUpDown _limAtraso = Numero(20, 5000, 0), _limCpu = Numero(50, 100, 0), _limRam = Numero(1, 50, 0),
        _limDisco = Numero(10, 5000, 0), _limDpc = Numero(0.1m, 100, 1), _limVram = Numero(50, 100, 0), _limTemp = Numero(50, 115, 0);

    private EstadoInstalacao? _estado;

    public JanelaPrincipal()
    {
        Text = "Monitex PC - Configurações";
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(700, 620);
        MinimumSize = new Size(640, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icone();

        _tecla.Items.AddRange(Atalho.Teclas);
        _abas.TabPages.Add(AbaInstalacao());
        _abas.TabPages.Add(AbaHistorico());
        _abas.TabPages.Add(AbaInicializacao());
        _abas.TabPages.Add(AbaPainel());
        _abas.TabPages.Add(AbaDeteccao());

        var rodape = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var salvar = Botao("Salvar e aplicar"); var fechar = Botao("Fechar");
        salvar.Click += (_, _) => Salvar();
        fechar.Click += (_, _) => Close();
        AcceptButton = salvar;
        rodape.Controls.AddRange([fechar, salvar]);

        Controls.Add(_abas);
        Controls.Add(rodape);
        Controls.Add(_status);

        CarregarConfiguracao();
        AtualizarEstado();
    }

    public void SelecionarAba(int i) => _abas.SelectedIndex = Math.Clamp(i, 0, _abas.TabCount - 1);

    // ------------------------------------------------------------------ abas

    private TabPage AbaInstalacao()
    {
        var p = Pagina("Instalação");
        var t = Tabela(p);
        t.Controls.Add(Titulo("Situação"));
        foreach (var l in new[] { _lblServico, _lblVersao, _lblAgente, _lblSensores, _lblDados }) t.Controls.Add(l);
        var botoes = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        botoes.Controls.AddRange([_btnInstalar, _btnServico, _btnPainel, _btnDesinstalar]);
        t.Controls.Add(botoes);
        t.Controls.Add(_btnPawnIO);
        _lblAviso.ForeColor = Color.FromArgb(150, 90, 0);
        t.Controls.Add(_lblAviso);

        _btnInstalar.Click += (_, _) => Executar("Instalando...", () => Instalador.Instalar(new(_chkServico.Checked, _chkAgente.Checked)), "Instalado.");
        _btnServico.Click += (_, _) => Executar("Aguarde...", () => { if (_estado?.ServicoRodando == true) Instalador.PararServico(); else Instalador.IniciarServico(); }, "Pronto.");
        _btnPainel.Click += (_, _) => Instalador.AbrirPainel((int)_porta.Value);
        _btnDesinstalar.Click += (_, _) => Desinstalar();
        _btnPawnIO.Click += (_, _) => InstalarPawnIO();
        return p;
    }

    private TabPage AbaHistorico()
    {
        var p = Pagina("Histórico");
        var t = Tabela(p);
        t.Controls.Add(Titulo("Quanto tempo guardar"));
        t.Controls.Add(Linha("Dados detalhados (1 amostra por segundo):", _diasDetalhe, "dias"));
        t.Controls.Add(Linha("Resumos por minuto (média, mínimo e máximo):", _diasResumo, "dias"));
        t.Controls.Add(Nota("Os eventos de engasgo e seus diagnósticos (com a janela de antes/durante/depois) são guardados para sempre."));
        t.Controls.Add(_lblEstimativa);
        _diasDetalhe.ValueChanged += (_, _) => AtualizarEstimativa();
        _diasResumo.ValueChanged += (_, _) => AtualizarEstimativa();
        return p;
    }

    private TabPage AbaInicializacao()
    {
        var p = Pagina("Inicialização");
        var t = Tabela(p);
        t.Controls.Add(Titulo("Ao ligar o computador"));
        t.Controls.Add(_chkServico);
        t.Controls.Add(Nota("Desligado: a coleta só acontece se você iniciar o serviço manualmente (aba Instalação). Engasgos sem o serviço rodando não são registrados."));
        t.Controls.Add(_chkAgente);
        t.Controls.Add(Nota("O agente é o ícone perto do relógio: atalho de marcação e detecção de janelas \"Não respondendo\". Sem ele, o resto continua funcionando."));
        return p;
    }

    private TabPage AbaPainel()
    {
        var p = Pagina("Painel e atalho");
        var t = Tabela(p);
        t.Controls.Add(Titulo("Painel"));
        t.Controls.Add(Linha("Porta do painel (http://localhost:porta/):", _porta, ""));
        t.Controls.Add(Nota("Só mude se outro programa já usar a porta 47800. O painel só aceita conexões do próprio computador."));
        t.Controls.Add(Titulo("Atalho para marcar um engasgo"));
        var linha = new FlowLayoutPanel { AutoSize = true };
        linha.Controls.AddRange([_chkCtrl, _chkAlt, _chkShift, _chkWin, new Label { Text = "+", AutoSize = true, Margin = new Padding(4, 6, 4, 0) }, _tecla]);
        t.Controls.Add(linha);
        t.Controls.Add(Nota("Escolha uma combinação que jogos e programas não usem. O agente avisa se outro programa já tiver reservado o atalho."));
        return p;
    }

    private TabPage AbaDeteccao()
    {
        var p = Pagina("Detecção");
        var t = Tabela(p);
        t.Controls.Add(Titulo("Fontes de dados"));
        t.Controls.Add(_chkSensores);
        t.Controls.Add(_chkEtw);
        t.Controls.Add(Titulo("Limites (a partir de quanto vira evento)"));
        t.Controls.Add(Linha("Congelamento do sistema:", _limAtraso, "ms"));
        t.Controls.Add(Linha("CPU saturada (por 3 s):", _limCpu, "%"));
        t.Controls.Add(Linha("RAM disponível abaixo de:", _limRam, "%"));
        t.Controls.Add(Linha("Tempo de resposta do disco:", _limDisco, "ms"));
        t.Controls.Add(Linha("Demora de driver (DPC):", _limDpc, "ms"));
        t.Controls.Add(Linha("VRAM ocupada:", _limVram, "%"));
        t.Controls.Add(Linha("Temperatura máxima da CPU (Tjmax):", _limTemp, "°C"));
        t.Controls.Add(Nota("A temperatura máxima depende do processador (ex.: Ryzen 5000 = 90 °C, muitos Intel = 100 °C). Consulte o fabricante."));
        var padroes = Botao("Restaurar padrões");
        padroes.Click += (_, _) => { var d = new Configuracao(); PreencherDeteccao(d); };
        t.Controls.Add(padroes);
        return p;
    }

    // ------------------------------------------------------------------ dados <-> tela

    private void CarregarConfiguracao()
    {
        var (cfg, erro) = Configuracao.Carregar();
        if (erro is not null) MostrarStatus(erro, aviso: true);
        _diasDetalhe.Value = cfg.DiasDetalhado;
        _diasResumo.Value = cfg.DiasResumo;
        _porta.Value = cfg.Porta;
        Atalho.TentarLer(cfg.Atalho, out var a, out _);
        _chkCtrl.Checked = (a.Modificadores & Atalho.Ctrl) != 0;
        _chkAlt.Checked = (a.Modificadores & Atalho.Alt) != 0;
        _chkShift.Checked = (a.Modificadores & Atalho.Shift) != 0;
        _chkWin.Checked = (a.Modificadores & Atalho.Win) != 0;
        _tecla.SelectedItem = a.Texto?.Split('+').Last() ?? "F12";
        PreencherDeteccao(cfg);
        AtualizarEstimativa();
    }

    private void PreencherDeteccao(Configuracao cfg)
    {
        _chkSensores.Checked = cfg.Sensores;
        _chkEtw.Checked = cfg.Etw;
        var l = cfg.Limiares;
        _limAtraso.Value = (decimal)l.AtrasoSistemaMs; _limCpu.Value = (decimal)l.CpuPct; _limRam.Value = (decimal)l.MemoriaDisponivelPctMin;
        _limDisco.Value = (decimal)l.DiscoLatenciaMs; _limDpc.Value = (decimal)l.DpcMs; _limVram.Value = (decimal)l.VramPct; _limTemp.Value = (decimal)l.CpuTemperaturaC;
    }

    private Configuracao LerTela()
    {
        var mods = new List<string>();
        if (_chkCtrl.Checked) mods.Add("Ctrl");
        if (_chkAlt.Checked) mods.Add("Alt");
        if (_chkShift.Checked) mods.Add("Shift");
        if (_chkWin.Checked) mods.Add("Win");
        mods.Add(_tecla.SelectedItem as string ?? "F12");
        return new Configuracao
        {
            Porta = (int)_porta.Value,
            Atalho = string.Join("+", mods),
            DiasDetalhado = (int)_diasDetalhe.Value,
            DiasResumo = (int)_diasResumo.Value,
            Sensores = _chkSensores.Checked,
            Etw = _chkEtw.Checked,
            Limiares = new LimiaresConfig
            {
                AtrasoSistemaMs = (double)_limAtraso.Value, CpuPct = (double)_limCpu.Value, MemoriaDisponivelPctMin = (double)_limRam.Value,
                DiscoLatenciaMs = (double)_limDisco.Value, DpcMs = (double)_limDpc.Value, VramPct = (double)_limVram.Value, CpuTemperaturaC = (double)_limTemp.Value,
            },
        };
    }

    private void AtualizarEstimativa()
    {
        double mb = (double)_diasDetalhe.Value * MbPorDiaDetalhe + (double)_diasResumo.Value * MbPorDiaResumo;
        _lblEstimativa.Text = $"Espaço estimado: ~{(mb >= 1024 ? $"{mb / 1024:F1} GB" : $"{mb:F0} MB")} " +
                              $"(~{MbPorDiaDetalhe:F0} MB por dia de detalhe + ~{MbPorDiaResumo:F1} MB por dia de resumo, mais os eventos). " +
                              $"Estimativa medida em um PC com ~240 processos; varia conforme o seu.";
    }

    private void AtualizarEstado()
    {
        _estado = Instalador.Estado();
        var e = _estado;
        _lblServico.Text = $"Serviço: {e.StatusServico}" + (e.Instalado ? (e.ServicoAutomatico ? " · inicia com o Windows" : " · início manual") : "");
        _lblVersao.Text = $"Versão instalada: {e.VersaoInstalada ?? "—"}    Versão deste pacote: {(e.PacoteDisponivel ? e.VersaoPacote : "— (pastas servico/agente não estão ao lado do configurador)")}";
        _lblAgente.Text = $"Agente na bandeja: {(e.AgenteRodando ? "rodando" : "parado")}" + (e.AgenteNoLogin ? " · inicia ao entrar no Windows" : "");
        _lblSensores.Text = $"Driver de sensores (PawnIO): {(e.PawnIOInstalado ? "instalado" : "não instalado: sem temperatura e clock real da CPU")}";
        _lblDados.Text = $"Dados: {e.BytesDados / 1048576.0:F0} MB em {Configuracao.PastaDados}";
        _chkServico.Checked = !e.Instalado || e.ServicoAutomatico;
        _chkAgente.Checked = !e.Instalado || e.AgenteNoLogin;

        _btnInstalar.Text = e.Instalado ? "Atualizar / reinstalar" : "Instalar";
        _btnInstalar.Enabled = e.PacoteDisponivel;
        _btnServico.Text = e.ServicoRodando ? "Parar serviço" : "Iniciar serviço";
        _btnServico.Enabled = _btnDesinstalar.Enabled = _btnPainel.Enabled = e.Instalado;
        _btnPawnIO.Enabled = !e.PawnIOInstalado;
        _lblAviso.Text = !e.PacoteDisponivel && !e.Instalado
            ? "Para instalar, abra este configurador a partir da pasta extraída do .zip (com as pastas servico e agente)."
            : e.LegadoPresente ? "Foi encontrada uma instalação antiga (MonitorPC). Ela será removida e os dados migrados ao instalar." : "";
    }

    // ------------------------------------------------------------------ ações

    private void Salvar()
    {
        var cfg = LerTela();
        var erros = cfg.Validar();
        if (erros.Count > 0) { MessageBox.Show(this, string.Join("\n", erros), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        Executar("Aplicando...", () => Instalador.Aplicar(cfg, new(_chkServico.Checked, _chkAgente.Checked)),
            _estado?.Instalado == true ? "Configuração aplicada (serviço reiniciado)." : "Configuração salva; vale a partir da instalação.");
    }

    private void Desinstalar()
    {
        var r = MessageBox.Show(this, "Remover o Monitex PC deste computador?\n\nSim: remove o programa e MANTÉM o histórico.\nNão: remove o programa e APAGA o histórico.\nCancelar: não faz nada.",
            "Desinstalar", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
        if (r == DialogResult.Cancel) return;
        Executar("Desinstalando...", () => Instalador.Desinstalar(apagarDados: r == DialogResult.No), "Desinstalado.");
    }

    private void InstalarPawnIO()
    {
        var r = MessageBox.Show(this,
            "O PawnIO é um driver gratuito (de terceiros, assinado) que permite ler a temperatura e o clock real da CPU.\n\n" +
            "Ele será baixado pelo winget, do repositório oficial do autor (namazso/PawnIO.Setup). Para removê-lo depois: winget uninstall namazso.PawnIO\n\nContinuar?",
            "Driver de sensores", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (r != DialogResult.OK) return;
        Executar("Instalando o PawnIO (pode levar 1 minuto)...", () =>
        {
            var (ok, saida) = Instalador.InstalarPawnIO();
            if (!ok) throw new InvalidOperationException("winget falhou:\n" + saida.Trim());
            if (Instalador.Estado().Instalado) { Instalador.PararServico(); Instalador.IniciarServico(); }
        }, "PawnIO instalado. Serviço reiniciado para ler os sensores.");
    }

    private void Executar(string msg, Action acao, string sucesso)
    {
        UseWaitCursor = true; Enabled = false; MostrarStatus(msg);
        Application.DoEvents();
        Task.Run(acao).ContinueWith(t => BeginInvoke(() =>
        {
            UseWaitCursor = false; Enabled = true;
            if (t.Exception is { } ex)
            {
                var e = ex.InnerException ?? ex;
                MostrarStatus("Erro: " + e.Message, aviso: true);
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else MostrarStatus(sucesso);
            AtualizarEstado();
        }));
    }

    private void MostrarStatus(string texto, bool aviso = false)
    {
        _status.Text = texto;
        _status.ForeColor = aviso ? Color.FromArgb(170, 40, 40) : SystemColors.ControlText;
    }

    // ------------------------------------------------------------------ componentes

    private static TabPage Pagina(string titulo) => new(titulo) { Padding = new Padding(16), UseVisualStyleBackColor = true, AutoScroll = true };

    private static FlowLayoutPanel Tabela(TabPage p)
    {
        var t = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        p.Controls.Add(t);
        return t;
    }

    private static Label Titulo(string texto) => new() { Text = texto, AutoSize = true, Font = new Font("Segoe UI Semibold", 10.5f), Margin = new Padding(0, 10, 0, 6) };
    private static Label Rotulo() => new() { AutoSize = true, MaximumSize = new Size(620, 0), Margin = new Padding(0, 3, 0, 3) };
    private static Label Nota(string texto) => new() { Text = texto, AutoSize = true, MaximumSize = new Size(620, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(20, 0, 0, 10) };
    private static CheckBox Caixa(string texto) => new() { Text = texto, AutoSize = true, Margin = new Padding(0, 4, 8, 2) };
    private static Button Botao(string texto) => new() { Text = texto, AutoSize = true, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 0, 8, 6) };

    private static NumericUpDown Numero(decimal min, decimal max, int casas) =>
        new() { Minimum = min, Maximum = max, DecimalPlaces = casas, Width = 80, Increment = casas > 0 ? 0.5m : 1, TextAlign = HorizontalAlignment.Right };

    private static FlowLayoutPanel Linha(string rotulo, Control campo, string unidade)
    {
        var f = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        f.Controls.Add(new Label { Text = rotulo, Width = 300, TextAlign = ContentAlignment.MiddleLeft, Height = 28 });
        f.Controls.Add(campo);
        if (unidade.Length > 0) f.Controls.Add(new Label { Text = unidade, AutoSize = true, Margin = new Padding(6, 6, 0, 0) });
        return f;
    }

    /// <summary>Mesmo desenho do ícone do agente (círculo com "pulso").</summary>
    private static Icon Icone()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var fundo = new SolidBrush(Color.FromArgb(32, 36, 44));
            g.FillEllipse(fundo, 1, 1, 30, 30);
            using var caneta = new Pen(Color.FromArgb(94, 234, 212), 3f) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
            g.DrawLines(caneta, new PointF[] { new(5, 17), new(11, 17), new(14, 9), new(18, 24), new(21, 17), new(27, 17) });
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
