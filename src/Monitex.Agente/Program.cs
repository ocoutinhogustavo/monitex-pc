// Monitex.Agente: ícone na bandeja, roda na sessão do usuário (o serviço não enxerga a área de trabalho).
//  - atalho configurável (padrão Ctrl+Alt+F12): marca "travou agora" (referência para validar o detector)
//  - a cada 2 s envia ao serviço a lista de janelas "Não respondendo" (IsHungAppWindow)
//  - menu: abrir o painel, marcar, sair
//  Porta e atalho vêm de %ProgramData%\Monitex\config.json e são recarregados quando o arquivo muda.

using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using Monitex.Config;

namespace Monitex.Agente;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\Monitex.Agente", out bool primeiro);
        if (!primeiro) return; // já existe um agente nesta sessão

        int? porta = null; // --porta tem prioridade sobre o config.json (útil em desenvolvimento)
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--porta" && int.TryParse(args[i + 1], out int p)) porta = p;

        ApplicationConfiguration.Initialize();
        Application.Run(new ContextoAgente(porta));
    }
}

internal sealed partial class ContextoAgente : ApplicationContext
{
    private const int IdAtalho = 1;
    private const string Nome = "Monitex PC";
    private readonly NotifyIcon _icone;
    private readonly JanelaMensagens _janela;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _recarga = new() { Interval = 700 };
    private readonly FileSystemWatcher? _observador;
    private readonly int? _portaForcada;
    private HttpClient _http = null!;
    private string _url = "";
    private string _atalhoTexto = "";
    private bool _atalhoRegistrado;
    private readonly ToolStripMenuItem _status = new("Status: verificando...") { Enabled = false };
    private readonly ToolStripMenuItem _itemMarcar;
    private bool _conectado = true;
    private bool _enviando;

    public ContextoAgente(int? portaForcada)
    {
        _portaForcada = portaForcada;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir painel", null, (_, _) => AbrirPainel());
        _itemMarcar = new ToolStripMenuItem("Marcar engasgo agora", null, async (_, _) => await Marcar());
        menu.Items.Add(_itemMarcar);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_status);
        menu.Items.Add("Sair do agente", null, (_, _) => Sair());

        _icone = new NotifyIcon { Icon = CriarIcone(), Text = Nome, Visible = true, ContextMenuStrip = menu };
        _icone.DoubleClick += (_, _) => AbrirPainel();
        _janela = new JanelaMensagens(async () => await Marcar());

        AplicarConfiguracao(primeiraVez: true);

        // Recarrega quando o configurador salvar (com um pequeno atraso: a gravação troca o arquivo inteiro).
        try
        {
            Directory.CreateDirectory(Configuracao.PastaDados);
            _observador = new FileSystemWatcher(Configuracao.PastaDados, "config.json")
                { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime, EnableRaisingEvents = true };
            FileSystemEventHandler h = (_, _) => _janela.Invocar(() => { _recarga.Stop(); _recarga.Start(); });
            _observador.Changed += h; _observador.Created += h;
            _observador.Renamed += (_, _) => _janela.Invocar(() => { _recarga.Stop(); _recarga.Start(); });
        }
        catch { /* sem observador: vale a configuração lida na partida */ }
        _recarga.Tick += (_, _) => { _recarga.Stop(); AplicarConfiguracao(primeiraVez: false); };

        _timer.Tick += async (_, _) => await EnviarJanelasTravadas();
        _timer.Start();
    }

    private void AplicarConfiguracao(bool primeiraVez)
    {
        var (cfg, erro) = Configuracao.Carregar();
        int porta = _portaForcada ?? cfg.Porta;
        string url = $"http://localhost:{porta}/";
        if (url != _url)
        {
            _url = url;
            _http?.Dispose();
            _http = new HttpClient { BaseAddress = new Uri(_url), Timeout = TimeSpan.FromSeconds(2) };
            _http.DefaultRequestHeaders.Add("X-Monitex", "agente");
        }

        if (cfg.Atalho != _atalhoTexto || !_atalhoRegistrado)
        {
            if (_atalhoRegistrado) UnregisterHotKey(_janela.Handle, IdAtalho);
            _atalhoRegistrado = false;
            _atalhoTexto = cfg.Atalho;
            if (Atalho.TentarLer(cfg.Atalho, out var a, out _))
            {
                _atalhoRegistrado = RegisterHotKey(_janela.Handle, IdAtalho, a.Modificadores | 0x4000 /*MOD_NOREPEAT*/, a.TeclaVirtual);
                if (!_atalhoRegistrado)
                    _icone.ShowBalloonTip(5000, Nome, $"Não foi possível registrar {a.Texto} (outro programa já usa). Use o menu do ícone para marcar.", ToolTipIcon.Warning);
            }
        }
        _itemMarcar.Text = _atalhoRegistrado ? $"Marcar engasgo agora ({_atalhoTexto})" : "Marcar engasgo agora";
        if (erro is not null && !primeiraVez) _icone.ShowBalloonTip(4000, Nome, erro, ToolTipIcon.Warning);
    }

    private async Task Marcar()
    {
        try
        {
            using var r = await _http.PostAsync("api/agente/marcacao", new StringContent("{}", Encoding.UTF8, "application/json"));
            r.EnsureSuccessStatusCode();
            _icone.ShowBalloonTip(2000, Nome, "Engasgo marcado. O diagnóstico fica pronto em ~30 s.", ToolTipIcon.Info);
        }
        catch
        {
            _icone.ShowBalloonTip(4000, Nome, "O serviço do Monitex não respondeu; a marcação não foi registrada.", ToolTipIcon.Error);
        }
    }

    private async Task EnviarJanelasTravadas()
    {
        if (_enviando) return; // não empilha envios se o serviço estiver lento
        _enviando = true;
        try
        {
            var janelas = JanelasTravadas();
            using var r = await _http.PostAsJsonAsync("api/agente/janelas", new { janelas });
            AtualizarStatus(r.IsSuccessStatusCode);
        }
        catch { AtualizarStatus(false); }
        finally { _enviando = false; }
    }

    private void AtualizarStatus(bool ok)
    {
        _status.Text = ok ? "Status: conectado ao serviço" : "Status: serviço não encontrado";
        _icone.Text = ok ? Nome : $"{Nome}: serviço não encontrado";
        _conectado = ok;
    }

    private static List<object> JanelasTravadas()
    {
        var lista = new List<object>();
        var classe = new StringBuilder(64);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /*GW_OWNER*/) != 0) return true;
            if (!IsHungAppWindow(hwnd)) return true;
            classe.Clear();
            GetClassNameW(hwnd, classe, classe.Capacity);
            if (classe.ToString() == "Ghost") return true; // janela "fantasma" que o Windows cria no lugar da travada
            int len = GetWindowTextLengthW(hwnd);
            var titulo = new StringBuilder(Math.Max(len + 1, 1));
            GetWindowTextW(hwnd, titulo, titulo.Capacity);
            GetWindowThreadProcessId(hwnd, out uint pid);
            string nome;
            try { nome = Process.GetProcessById((int)pid).ProcessName + ".exe"; } catch { nome = "?"; }
            lista.Add(new { pid = (int)pid, processo = nome, titulo = titulo.ToString() });
            return true;
        }, 0);
        return lista;
    }

    private void AbrirPainel()
    {
        if (!_conectado) _icone.ShowBalloonTip(3000, Nome, "O serviço parece parado; o painel pode não abrir.", ToolTipIcon.Warning);
        Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
    }

    private void Sair()
    {
        _timer.Stop();
        _observador?.Dispose();
        UnregisterHotKey(_janela.Handle, IdAtalho);
        _icone.Visible = false;
        _icone.Dispose();
        _janela.DestroyHandle();
        ExitThread();
    }

    /// <summary>Ícone desenhado em código (sem arquivo): círculo com um "pulso".</summary>
    private static Icon CriarIcone()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fundo = new SolidBrush(Color.FromArgb(255, 32, 36, 44));
            g.FillEllipse(fundo, 1, 1, 30, 30);
            using var caneta = new Pen(Color.FromArgb(255, 94, 234, 212), 3f) { LineJoin = LineJoin.Round };
            g.DrawLines(caneta, new PointF[] { new(5, 17), new(11, 17), new(14, 9), new(18, 24), new(21, 17), new(27, 17) });
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Janela invisível que só recebe WM_HOTKEY.</summary>
    private sealed class JanelaMensagens : NativeWindow
    {
        private readonly Func<Task> _aoAtalho;
        private readonly System.Threading.SynchronizationContext? _ui = System.Threading.SynchronizationContext.Current;
        public JanelaMensagens(Func<Task> aoAtalho) { _aoAtalho = aoAtalho; CreateHandle(new CreateParams()); }
        /// <summary>Executa na thread da interface (o FileSystemWatcher dispara em outra thread).</summary>
        public void Invocar(Action a) { if (_ui is null) a(); else _ui.Post(_ => a(), null); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 /*WM_HOTKEY*/ && m.WParam == IdAtalho) _ = _aoAtalho();
            base.WndProc(ref m);
        }
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsHungAppWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint hwnd, uint cmd);
    [LibraryImport("user32.dll")] private static partial int GetWindowTextLengthW(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder name, int max);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
