using Monitex.Config;

namespace Monitex.Testes;

public class AtalhoTestes
{
    [Theory]
    [InlineData("Ctrl+Alt+F12", Atalho.Ctrl | Atalho.Alt, 0x7Bu, "Ctrl+Alt+F12")]
    [InlineData("alt + ctrl + f12", Atalho.Ctrl | Atalho.Alt, 0x7Bu, "Ctrl+Alt+F12")] // ordem e caixa normalizadas
    [InlineData("Win+Shift+M", Atalho.Win | Atalho.Shift, (uint)'M', "Shift+Win+M")]
    [InlineData("Ctrl+9", Atalho.Ctrl, (uint)'9', "Ctrl+9")]
    [InlineData("Ctrl+F1", Atalho.Ctrl, 0x70u, "Ctrl+F1")]
    public void LeAtalhosValidos(string texto, uint mods, uint vk, string normalizado)
    {
        Assert.True(Atalho.TentarLer(texto, out var a, out var erro), erro);
        Assert.Equal(mods, a.Modificadores);
        Assert.Equal(vk, a.TeclaVirtual);
        Assert.Equal(normalizado, a.Texto);
    }

    [Theory]
    [InlineData("F12")]            // sem modificador: sequestraria uma tecla comum
    [InlineData("Ctrl+Alt")]       // sem tecla
    [InlineData("Ctrl+F12+F11")]   // duas teclas
    [InlineData("Ctrl+Esc")]       // tecla não suportada
    [InlineData("")]
    [InlineData(null)]
    public void RecusaAtalhosInvalidos(string? texto) => Assert.False(Atalho.TentarLer(texto, out _, out _));
}

public class ConfiguracaoTestes : IDisposable
{
    private readonly string _pasta = Path.Combine(Path.GetTempPath(), "monitex-cfg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_pasta, true); } catch { } }

    [Fact]
    public void ArquivoAusente_UsaPadroesSemErro()
    {
        var (cfg, erro) = Configuracao.Carregar(Path.Combine(_pasta, "nao-existe.json"));
        Assert.Null(erro);
        Assert.Equal(47800, cfg.Porta);
        Assert.Equal(7, cfg.DiasDetalhado);
    }

    [Fact]
    public void SalvaECarrega()
    {
        string c = Path.Combine(_pasta, "config.json");
        var cfg = new Configuracao { Porta = 48000, DiasDetalhado = 14, DiasResumo = 180, Atalho = "Ctrl+Shift+M", Etw = false };
        cfg.Limiares.CpuTemperaturaC = 100;
        cfg.Salvar(c);
        var (lida, erro) = Configuracao.Carregar(c);
        Assert.Null(erro);
        Assert.Equal(48000, lida.Porta);
        Assert.Equal(14, lida.DiasDetalhado);
        Assert.Equal("Ctrl+Shift+M", lida.Atalho);
        Assert.False(lida.Etw);
        Assert.Equal(100, lida.Limiares.CpuTemperaturaC);
        Assert.False(File.Exists(c + ".tmp")); // gravação atômica não deixa resto
    }

    [Fact]
    public void JsonCorrompido_UsaPadroesEInformaOMotivo()
    {
        Directory.CreateDirectory(_pasta);
        string c = Path.Combine(_pasta, "config.json");
        File.WriteAllText(c, "{ isto não é json");
        var (cfg, erro) = Configuracao.Carregar(c);
        Assert.NotNull(erro);
        Assert.Equal(47800, cfg.Porta);
    }

    [Fact]
    public void ValoresForaDaFaixa_SaoRecusados()
    {
        var cfg = new Configuracao { Porta = 80, DiasDetalhado = 30, DiasResumo = 10, Atalho = "F12" };
        cfg.Limiares.CpuTemperaturaC = 200;
        var erros = cfg.Validar();
        Assert.Contains(erros, e => e.Contains("porta"));
        Assert.Contains(erros, e => e.Contains("resumo"));
        Assert.Contains(erros, e => e.Contains("atalho"));
        Assert.Contains(erros, e => e.Contains("temperatura"));
        Assert.Throws<InvalidOperationException>(() => cfg.Salvar(Path.Combine(_pasta, "x.json")));
    }

    [Fact]
    public void ArquivoComValorInvalido_NaoEhUsadoParcialmente()
    {
        Directory.CreateDirectory(_pasta);
        string c = Path.Combine(_pasta, "config.json");
        File.WriteAllText(c, """{ "porta": 22, "diasDetalhado": 30 }""");
        var (cfg, erro) = Configuracao.Carregar(c);
        Assert.NotNull(erro);
        Assert.Equal(7, cfg.DiasDetalhado); // tudo padrão, não meio-a-meio
    }
}
