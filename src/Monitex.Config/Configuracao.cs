using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monitex.Config;

/// <summary>Limites de detecção editáveis pelo usuário. Os demais ficam com os padrões do detector.</summary>
public sealed class LimiaresConfig
{
    public double AtrasoSistemaMs { get; set; } = 100;
    public double CpuPct { get; set; } = 95;
    public double MemoriaDisponivelPctMin { get; set; } = 5;
    public double DiscoLatenciaMs { get; set; } = 100;
    public double DpcMs { get; set; } = 2;
    public double VramPct { get; set; } = 95;
    /// <summary>Temperatura máxima da CPU (Tjmax). Padrão 90 °C; varia por modelo: consulte o fabricante.</summary>
    public double CpuTemperaturaC { get; set; } = 90;
}

/// <summary>
/// Configuração do Monitex, salva em %ProgramData%\Monitex\config.json.
/// Ausente ou inválida = padrões (o motivo é devolvido para ser exibido/logado).
/// O início automático NÃO fica aqui: é estado do Windows (tipo de início do serviço e
/// chave Run do usuário), lido e alterado pelo configurador.
/// </summary>
public sealed class Configuracao
{
    public const int PortaPadrao = 47800;
    public const string AtalhoPadrao = "Ctrl+Alt+F12";

    public int Porta { get; set; } = PortaPadrao;
    public string Atalho { get; set; } = AtalhoPadrao;
    public int DiasDetalhado { get; set; } = 7;
    public int DiasResumo { get; set; } = 90;
    public bool Sensores { get; set; } = true;
    public bool Etw { get; set; } = true;
    public LimiaresConfig Limiares { get; set; } = new();

    public static string PastaDados => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Monitex");
    public static string CaminhoPadrao => Path.Combine(PastaDados, "config.json");

    public static (Configuracao Config, string? Erro) Carregar(string? caminho = null)
    {
        caminho ??= CaminhoPadrao;
        try
        {
            if (!File.Exists(caminho)) return (new Configuracao(), null);
            var cfg = JsonSerializer.Deserialize(File.ReadAllText(caminho), JsonConfig.Default.Configuracao) ?? new Configuracao();
            cfg.Limiares ??= new LimiaresConfig();
            cfg.Atalho ??= AtalhoPadrao;
            var erros = cfg.Validar();
            return erros.Count == 0 ? (cfg, null) : (new Configuracao(), "configuração inválida, usando padrões: " + string.Join("; ", erros));
        }
        catch (Exception e)
        {
            return (new Configuracao(), $"não foi possível ler {caminho}, usando padrões: {e.Message}");
        }
    }

    /// <summary>Grava de forma atômica (arquivo temporário + troca), para nunca deixar um JSON pela metade.</summary>
    public void Salvar(string? caminho = null)
    {
        var erros = Validar();
        if (erros.Count > 0) throw new InvalidOperationException(string.Join("; ", erros));
        caminho ??= CaminhoPadrao;
        Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
        string temp = caminho + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonConfig.Default.Configuracao));
        File.Move(temp, caminho, overwrite: true);
    }

    public List<string> Validar()
    {
        var e = new List<string>();
        if (Porta is < 1024 or > 65535) e.Add("porta deve estar entre 1024 e 65535");
        if (!Config.Atalho.TentarLer(Atalho, out _, out var erroAtalho)) e.Add($"atalho inválido: {erroAtalho}");
        if (DiasDetalhado is < 1 or > 90) e.Add("dias de dados detalhados deve estar entre 1 e 90");
        if (DiasResumo < DiasDetalhado || DiasResumo > 3650) e.Add("dias de resumo deve ser ≥ dias detalhados e ≤ 3650");
        var l = Limiares;
        if (l.AtrasoSistemaMs is < 20 or > 5000) e.Add("limite de congelamento deve estar entre 20 e 5000 ms");
        if (l.CpuPct is < 50 or > 100) e.Add("limite de CPU deve estar entre 50% e 100%");
        if (l.MemoriaDisponivelPctMin is < 1 or > 50) e.Add("limite de RAM disponível deve estar entre 1% e 50%");
        if (l.DiscoLatenciaMs is < 10 or > 5000) e.Add("limite de disco deve estar entre 10 e 5000 ms");
        if (l.DpcMs is < 0.1 or > 100) e.Add("limite de DPC deve estar entre 0,1 e 100 ms");
        if (l.VramPct is < 50 or > 100) e.Add("limite de VRAM deve estar entre 50% e 100%");
        if (l.CpuTemperaturaC is < 50 or > 115) e.Add("temperatura máxima da CPU deve estar entre 50 e 115 °C");
        return e;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(Configuracao))]
internal sealed partial class JsonConfig : JsonSerializerContext;
