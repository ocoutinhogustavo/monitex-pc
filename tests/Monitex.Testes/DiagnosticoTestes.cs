using Monitex.Nucleo.Analise;
using Monitex.Nucleo.Coleta;
using static Monitex.Testes.Fabrica;

namespace Monitex.Testes;

public class DiagnosticoTestes
{
    private static EventoDetectado Congelamento(int ini, int fim) =>
        new(TipoEvento.AtrasoSistema, CategoriaEvento.Sintoma, T0.AddSeconds(ini), T0.AddSeconds(fim), 400, "Sistema congelou", "teste");

    [Fact]
    public void PicoDeCpu_SoDuranteOEvento_DaConfiancaAlta_EApontaOProcesso()
    {
        var normal = new[] { Processo(100, "chrome.exe", 2), Processo(300, "jogo.exe", 1) };
        var pico = new[] { Processo(100, "chrome.exe", 2), Processo(300, "jogo.exe", 85) };
        var janela = Enumerable.Range(0, 100).Select(s => s is >= 60 and <= 63
            ? Amostra(s, cpu: 99, processos: pico, atrasoMs: 400)
            : Amostra(s, cpu: 10, processos: normal)).ToList();

        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 63), janela, null, []);

        var h = d.Hipoteses[0];
        Assert.Equal("cpu", h.Codigo);
        Assert.Equal("Alta", h.NivelConfianca);
        Assert.InRange(h.Confianca, 70, MotorDiagnostico.ConfiancaMaxima);
        // O pico (85%) é informado, não a média diluída pela janela.
        Assert.Contains(h.Processos, p => p.Nome == "jogo.exe" && p.Motivo.Contains("pico de 85"));
        Assert.Contains("correlação", d.Resumo);
    }

    [Fact]
    public void CpuAltaOTempoTodo_EhCronica_ConfiancaMenor()
    {
        var janela = Enumerable.Range(0, 100).Select(s => Amostra(s, cpu: 97)).ToList();
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 63), janela, null, []);
        var h = Assert.Single(d.Hipoteses, x => x.Codigo == "cpu");
        Assert.True(h.Confianca < 40, $"confiança {h.Confianca} deveria ser baixa para condição crônica");
    }

    [Fact]
    public void NadaAnormal_DizQueNaoEncontrou_EmVezDeInventar()
    {
        var janela = Enumerable.Range(0, 100).Select(s => Amostra(s)).ToList();
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 61), janela, null, []);
        var h = Assert.Single(d.Hipoteses);
        Assert.Equal("nenhuma", h.Codigo);
        Assert.Equal(0, h.Confianca);
        Assert.Contains("Nenhum recurso medido", d.Resumo);
    }

    [Fact]
    public void ConfiancaNuncaChegaA100()
    {
        // Tudo extremo e coincidente + condição sobreposta: ainda assim limitado.
        var janela = Enumerable.Range(0, 100).Select(s => s is >= 60 and <= 63
            ? Amostra(s, cpu: 100, fila: 100, dispMB: 200, paginas: 9000, latDiscoMs: 900, dpcMaxMs: 20, cpuTemp: 99)
            : Amostra(s)).ToList();
        var cond = new EventoDetectado(TipoEvento.CpuSaturada, CategoriaEvento.Condicao, T0.AddSeconds(59), T0.AddSeconds(63), 100, "CPU", "x");
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 63), janela, null, [cond]);
        Assert.All(d.Hipoteses, h => Assert.InRange(h.Confianca, 0, MotorDiagnostico.ConfiancaMaxima));
        Assert.True(d.Hipoteses.Count >= 5);
    }

    [Fact]
    public void FaltaDeMemoria_ApontaQuemCresceu()
    {
        var normal = new[] { Processo(100, "chrome.exe", 2, memMB: 800) };
        var cheio = new[] { Processo(100, "chrome.exe", 2, memMB: 9000, falhas: 3000) };
        var janela = Enumerable.Range(0, 100).Select(s => s is >= 55 and <= 63
            ? Amostra(s, dispMB: 900, paginas: 4000, processos: cheio)
            : Amostra(s, processos: normal)).ToList();
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 63), janela, null, []);
        var h = d.Hipoteses[0];
        Assert.Equal("memoria", h.Codigo);
        Assert.Contains(h.Processos, p => p.Nome == "chrome.exe");
    }

    [Fact]
    public void TemperaturaSemQuedaDeClock_EhConsequencia_ConfiancaBaixa()
    {
        // Caso real: carga de CPU levou a 85 °C e o clock subiu; não houve redução térmica.
        var janela = Enumerable.Range(0, 100).Select(s => s is >= 60 and <= 63
            ? Amostra(s, cpu: 98, cpuTemp: 86) with { Sensores = new AmostraSensores(86, [86], 80, 4000, 3900, [], [], [], []) }
            : Amostra(s, cpuTemp: 63) with { Sensores = new AmostraSensores(63, [63], 40, 3900, 900, [], [], [], []) }).ToList();
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 63), janela, null, []);
        Assert.Equal("cpu", d.Hipoteses[0].Codigo);
        var t = Assert.Single(d.Hipoteses, h => h.Codigo == "temperatura");
        Assert.True(t.Confianca <= 25, $"confiança {t.Confianca}");
        Assert.Contains(t.Evidencias, e => e.Contains("não houve redução"));
    }

    [Fact]
    public void SemLinhaDeBase_NaoMostraNormalComInterrogacao()
    {
        var janela = Enumerable.Range(0, 100).Select(s => s is >= 60 and <= 63 ? Amostra(s, cpu: 99) : Amostra(s)).ToList();
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 63), janela, null, []);
        Assert.DoesNotContain(d.Hipoteses.SelectMany(h => h.Evidencias), e => e.Contains("?"));
    }

    [Fact]
    public void PaginasComRamSobrando_NaoEhFaltaDeMemoria()
    {
        // Caso real: compilar um script gerou ~30 mil páginas/s com 50% de RAM livre.
        var janela = Enumerable.Range(0, 100).Select(s => s is >= 58 and <= 61 ? Amostra(s, dispMB: 16000, paginas: 30000) : Amostra(s)).ToList();
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 61), janela, null, []);
        Assert.DoesNotContain(d.Hipoteses, h => h.Codigo == "memoria");
        var h = Assert.Single(d.Hipoteses, x => x.Codigo == "carregamento");
        Assert.True(h.Confianca <= 40);

        var det = new Detector();
        var eventos = janela.SelectMany(det.Avaliar).Concat(det.Abertos).ToList();
        Assert.DoesNotContain(eventos, e => e.Tipo == TipoEvento.MemoriaPressionada);
    }

    [Fact]
    public void MarcacaoManual_OlhaOs15SegundosAnteriores()
    {
        var manual = new EventoDetectado(TipoEvento.MarcacaoManual, CategoriaEvento.Sintoma, T0.AddSeconds(70), T0.AddSeconds(70), 0, "Manual", "x");
        var (ini, fim) = MotorDiagnostico.JanelaDurante(manual);
        Assert.Equal(T0.AddSeconds(55), ini);
        Assert.Equal(T0.AddSeconds(70), fim);

        // Pico de disco 10 s antes do atalho deve ser encontrado.
        var janela = Enumerable.Range(0, 100).Select(s => s is >= 58 and <= 61 ? Amostra(s, latDiscoMs: 400) : Amostra(s)).ToList();
        var d = MotorDiagnostico.Diagnosticar(manual, janela, null, []);
        Assert.Equal("disco", d.Hipoteses[0].Codigo);
    }

    [Fact]
    public void SemSensoresESemEtw_RegistraLimitacoes()
    {
        var janela = Enumerable.Range(0, 100).Select(s => Amostra(s, cpuTemp: null) with { Sensores = null, Etw = null }).ToList();
        var d = MotorDiagnostico.Diagnosticar(Congelamento(60, 61), janela, null, []);
        Assert.Contains(d.Limitacoes, l => l.Contains("Temperatura"));
        Assert.Contains(d.Limitacoes, l => l.Contains("ETW"));
    }

    [Theory]
    [InlineData("CPU sobrecarregada", "CPU sobrecarregada")]          // sigla preservada (antes saía "cpu")
    [InlineData("Memória de vídeo (VRAM) esgotada", "memória de vídeo (VRAM) esgotada")]
    [InlineData("Disco lento ou sobrecarregado", "disco lento ou sobrecarregado")]
    public void ResumoPreservaSiglas(string titulo, string esperado) =>
        Assert.Equal(esperado, MotorDiagnostico.MinusculaInicial(titulo));

    [Theory]
    [InlineData(100, 90, 100, 10.0, 10.0, 80)]   // extremo, começou e terminou junto → alta
    [InlineData(100, 90, 100, 95.0, 95.0, 40)]   // já estava alto antes e depois → crônico
    public void Pontuar_PremiaCoincidenciaTemporal(double durante, double limiar, double extremo, double antes, double depois, int esperado)
    {
        Assert.Equal(esperado, MotorDiagnostico.Pontuar(durante, limiar, extremo, antes, depois));
    }
}
