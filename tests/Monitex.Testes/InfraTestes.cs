using Monitex.Nucleo;
using Monitex.Nucleo.Analise;
using Monitex.Nucleo.Armazenamento;
using Monitex.Nucleo.Coleta;
using Monitex.Nucleo.Nativo;
using Monitex.Nucleo.Servidor;
using static Monitex.Testes.Fabrica;

namespace Monitex.Testes;

public class ClassificadorTestes
{
    [Theory]
    [InlineData("\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\"", "navegador (principal)")]
    [InlineData("chrome.exe --type=renderer --renderer-client-id=7", "aba/renderer")]
    [InlineData("chrome.exe --type=renderer --extension-process --renderer-client-id=9", "extensão")]
    [InlineData("chrome.exe --type=gpu-process --gpu-preferences=x", "processo de GPU")]
    [InlineData("chrome.exe --type=utility --utility-sub-type=network.mojom.NetworkService --lang=pt-BR", "utilitário (NetworkService)")]
    [InlineData("chrome.exe --type=crashpad-handler", "relatório de falhas")]
    [InlineData(null, null)]
    public void TipoPelaLinhaComando(string? linha, string? esperado) =>
        Assert.Equal(esperado, ClassificadorProcessos.TipoPelaLinhaComando(linha));

    [Fact]
    public void LeLinhaDeComandoUmaVezPorProcesso_ESoParaNavegadores()
    {
        int leituras = 0;
        var c = new ClassificadorProcessos(_ => { leituras++; return "x --type=renderer"; });
        var lista = new List<AmostraProcesso> { Processo(1, "chrome.exe", 1), Processo(2, "notepad.exe", 1) };
        c.Classificar(lista);
        var r = c.Classificar([Processo(1, "chrome.exe", 1), Processo(2, "notepad.exe", 1)]);
        Assert.Equal(1, leituras);
        Assert.Equal("aba/renderer", r[0].Tipo);
        Assert.Null(r[1].Tipo);
    }

    [Fact]
    public void LinhaDeComandoReal_DoProprioProcesso()
    {
        // Verifica o P/Invoke contra um processo real (o próprio teste).
        string? linha = LinhaComando.Ler(Environment.ProcessId);
        Assert.False(string.IsNullOrEmpty(linha));
    }
}

public class MapaDriversTestes
{
    [Fact]
    public void ResolveEnderecoParaModuloComMaiorBaseMenorOuIgual()
    {
        var m = new MapaDrivers();
        m.Definir([(0x1000, "a.sys"), (0x5000, "b.sys"), (0x9000, "c.sys")]);
        Assert.Null(m.Resolver(0x0500));
        Assert.Equal("a.sys", m.Resolver(0x1000));
        Assert.Equal("a.sys", m.Resolver(0x4FFF));
        Assert.Equal("b.sys", m.Resolver(0x5001));
        Assert.Equal("c.sys", m.Resolver(0xFFFFF));
    }
}

public class BancoTestes : IDisposable
{
    private readonly string _pasta = Path.Combine(Path.GetTempPath(), "monitorpc-teste-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_pasta, true); } catch { } }

    [Fact]
    public void GravaEConsultaAmostrasEventosEMomento()
    {
        using var b = new Banco(Path.Combine(_pasta, "t.db"), TimeSpan.FromMilliseconds(50));
        var amostras = Enumerable.Range(0, 30).Select(s => Amostra(s, cpu: s)).ToList();
        foreach (var a in amostras) b.GravarAmostra(a);
        b.GravarProcessos(amostras[10].Instante, [Conversao.Compacto(Processo(7, "x.exe", 50))]);
        var e = new EventoDetectado(TipoEvento.AtrasoSistema, CategoriaEvento.Sintoma, amostras[12].Instante, amostras[14].Instante, 300, "Sistema congelou", "teste");
        var d = MotorDiagnostico.Diagnosticar(e, amostras, null, []);
        b.GravarEvento(e, d, amostras);
        b.Descarregar(TimeSpan.FromSeconds(10));
        Thread.Sleep(300);

        long de = Conversao.UnixMs(amostras[0].Instante), ate = Conversao.UnixMs(amostras[^1].Instante);
        var serie = b.ConsultarSerie(de, ate, ["cpu", "naoexiste"]);
        Assert.Equal(30, serie.Ts.Length);
        Assert.Equal(29, serie.Valores["cpu"][^1]);
        Assert.False(serie.Valores.ContainsKey("naoexiste")); // chave desconhecida é ignorada (sem SQL injection por nome de coluna)

        var eventos = b.ConsultarEventos(de - 1, ate + 1);
        var salvo = Assert.Single(eventos);
        Assert.Equal("AtrasoSistema", salvo.Tipo);
        var completo = b.ConsultarEvento(salvo.Id);
        Assert.NotNull(completo!.Value.DiagnosticoJson);
        Assert.Equal(30, completo.Value.JanelaJson.Count);

        var momento = b.ConsultarMomento(Conversao.UnixMs(amostras[10].Instante) + 400);
        Assert.Equal(10, momento.Metricas["cpu"]);
        Assert.Equal("x.exe", Assert.Single(momento.Processos).Nome);
    }

    [Fact]
    public void RetencaoApagaDetalhadoAntigoMasMantemEventos()
    {
        using var b = new Banco(Path.Combine(_pasta, "r.db"), TimeSpan.FromMilliseconds(50));
        var velha = Amostra(0) with { Instante = DateTime.Now.AddDays(-10) };
        var nova = Amostra(0) with { Instante = DateTime.Now.AddMinutes(-1) };
        b.GravarAmostra(velha); b.GravarAmostra(nova);
        b.GravarEvento(new EventoDetectado(TipoEvento.CpuSaturada, CategoriaEvento.Condicao, velha.Instante, velha.Instante, 99, "CPU", "x"), null, null);
        b.AplicarRetencao(DateTime.Now, new PoliticaRetencao(7, 90));
        b.Descarregar(TimeSpan.FromSeconds(10));
        Thread.Sleep(300);
        Assert.Equal(1, b.Estatisticas().Amostras);
        Assert.Equal(1, b.Estatisticas().Eventos);
    }
}

public class SegurancaHttpTestes
{
    [Theory]
    [InlineData("localhost:47800", true)]
    [InlineData("LOCALHOST:47800", true)]
    [InlineData("127.0.0.1:47800", true)]
    [InlineData("evil.com", false)]
    [InlineData("localhost:80", false)]
    [InlineData("localhost.evil.com:47800", false)]
    [InlineData(null, false)]
    public void SoAceitaHostLocal(string? host, bool esperado) => Assert.Equal(esperado, ServidorHttp.HostPermitido(host, 47800));
}
