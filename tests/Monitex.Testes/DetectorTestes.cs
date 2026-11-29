using Monitex.Nucleo.Analise;
using static Monitex.Testes.Fabrica;

namespace Monitex.Testes;

public class DetectorTestes
{
    private static List<EventoDetectado> Rodar(Detector d, IEnumerable<Monitex.Nucleo.Coleta.Amostra> amostras) =>
        amostras.SelectMany(d.Avaliar).ToList();

    [Fact]
    public void CpuSaturada_SoAbreAposPersistencia_EFechaAposSilencio()
    {
        var d = new Detector();
        // 2 s em 99%: abaixo da persistência de 3 s, não deve abrir.
        Rodar(d, [Amostra(0, cpu: 99), Amostra(1, cpu: 99), Amostra(2, cpu: 10)]);
        Assert.Empty(d.Abertos);

        // 4 s em 99% abrem; 5 s normais fecham.
        var fechados = Rodar(d, Enumerable.Range(10, 4).Select(s => Amostra(s, cpu: 99)));
        Assert.Empty(fechados);
        var aberto = Assert.Single(d.Abertos);
        Assert.Equal(TipoEvento.CpuSaturada, aberto.Tipo);
        Assert.Equal(T0.AddSeconds(10), aberto.Inicio); // início = primeira amostra ativa, não a da confirmação

        fechados = Rodar(d, Enumerable.Range(14, 5).Select(s => Amostra(s, cpu: 10)));
        var e = Assert.Single(fechados);
        Assert.Equal(CategoriaEvento.Condicao, e.Categoria);
        Assert.Equal(T0.AddSeconds(13), e.Fim); // última amostra ativa
        Assert.Empty(d.Abertos);
    }

    [Fact]
    public void AtrasoDaSonda_AbreSintomaNaPrimeiraAmostra()
    {
        var d = new Detector();
        d.Avaliar(Amostra(0, atrasoMs: 5));
        d.Avaliar(Amostra(1, atrasoMs: 350));
        var e = Assert.Single(d.Abertos);
        Assert.Equal(TipoEvento.AtrasoSistema, e.Tipo);
        Assert.Equal(CategoriaEvento.Sintoma, e.Categoria);
        Assert.Equal(350, e.ValorPico);
        // O congelamento começou "atraso" ms antes da amostra que o revelou (antes registrava duração 0 s).
        Assert.Equal(T0.AddSeconds(1).AddMilliseconds(-350), e.Inicio);
    }

    [Fact]
    public void SemSonda_NaoInventaAtraso()
    {
        var d = new Detector();
        Rodar(d, Enumerable.Range(0, 10).Select(s => Amostra(s, atrasoMs: null)));
        Assert.Empty(d.Abertos);
    }

    [Fact]
    public void MarcacaoManual_ViraEventoInstantaneo()
    {
        var d = new Detector();
        var t = T0.AddSeconds(5);
        d.SinalMarcacao(t);
        var e = Assert.Single(d.Avaliar(Amostra(6)));
        Assert.Equal(TipoEvento.MarcacaoManual, e.Tipo);
        Assert.Equal(t, e.Inicio);
        Assert.Equal(t, e.Fim);
        Assert.Empty(d.Avaliar(Amostra(7))); // não repete
    }

    [Fact]
    public void JanelaTravada_AbreRecuandoOAvisoEFechaQuandoSomeDoRelatorio()
    {
        var d = new Detector();
        var janela = new JanelaTravada(500, "app.exe", "Documento");
        d.SinalJanelas(T0.AddSeconds(10), [janela]);
        d.Avaliar(Amostra(10));
        var aberto = Assert.Single(d.Abertos);
        Assert.Equal(T0.AddSeconds(5), aberto.Inicio); // IsHungAppWindow só acusa após ~5 s
        Assert.Equal(500, aberto.Pid);

        d.SinalJanelas(T0.AddSeconds(20), []);
        var e = Assert.Single(d.Avaliar(Amostra(20)));
        Assert.Equal(TipoEvento.ProgramaNaoRespondendo, e.Tipo);
        Assert.Equal(T0.AddSeconds(20), e.Fim);
        Assert.Equal(15, e.ValorPico); // duração em segundos
    }

    [Fact]
    public void AgenteSemNoticias_FechaJanelaTravada()
    {
        var d = new Detector();
        d.SinalJanelas(T0, [new JanelaTravada(1, "x.exe", "X")]);
        d.Avaliar(Amostra(0));
        Assert.Single(d.Abertos);
        Assert.Single(d.Avaliar(Amostra(15))); // >10 s sem relatório
    }

    [Fact]
    public void DpcLongo_AbreCondicaoComDriver()
    {
        var d = new Detector();
        d.Avaliar(Amostra(0, dpcMaxMs: 4.2, dpcDriver: "ndis.sys"));
        var e = Assert.Single(d.Abertos);
        Assert.Equal(TipoEvento.LatenciaDriver, e.Tipo);
        Assert.Contains("ndis.sys", e.Descricao);
    }

    [Fact]
    public void SemSensores_NaoAbreTemperatura()
    {
        var d = new Detector();
        Rodar(d, Enumerable.Range(0, 10).Select(s => Amostra(s, cpuTemp: null)));
        Assert.DoesNotContain(d.Abertos, e => e.Tipo == TipoEvento.Temperatura);
    }
}
