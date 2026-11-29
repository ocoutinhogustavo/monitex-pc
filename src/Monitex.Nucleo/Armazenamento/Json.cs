using System.Text.Json;
using System.Text.Json.Serialization;
using Monitex.Nucleo.Analise;
using Monitex.Nucleo.Coleta;

namespace Monitex.Nucleo.Armazenamento;

/// <summary>Detalhes por segundo que não viram coluna (por núcleo, por disco, sensores...).</summary>
public sealed record DetalheAmostra(
    double[] Nucleos,
    double[] FrequenciasNucleos,
    IReadOnlyList<AmostraDisco> Discos,
    IReadOnlyList<AmostraRede> Redes,
    IReadOnlyList<string> GpuMotivosReducao,
    AmostraSensores? Sensores,
    IReadOnlyList<LatenciaDiscoEtw>? EtwDiscos,
    string? DpcDriver,
    string? IsrDriver,
    int TotalProcessos);

public sealed record ProcessoCompacto(int Pid, string Nome, string? Tipo, double Cpu, double Mem, double EsL, double EsE, double Falhas);

/// <summary>Um segundo da janela de um evento: métricas + processos relevantes.</summary>
public sealed record JanelaAmostraJson(long Ts, Dictionary<string, double?> M, IReadOnlyList<ProcessoCompacto> P, DetalheAmostra? D);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    UseStringEnumConverter = true, Converters = [typeof(DoubleCompacto)])]
[JsonSerializable(typeof(DetalheAmostra))]
[JsonSerializable(typeof(JanelaAmostraJson))]
[JsonSerializable(typeof(Diagnostico))]
[JsonSerializable(typeof(List<ProcessoCompacto>))]
[JsonSerializable(typeof(Dictionary<string, double?>))]
public sealed partial class JsonNucleo : JsonSerializerContext;

/// <summary>
/// Grava números com no máximo 2 casas decimais. Medido: precisão total (ex.: 0.7168921755417017)
/// deixava o detalhe de cada segundo com ~1,3 KB e o banco com ~155 MB/dia.
/// </summary>
public sealed class DoubleCompacto : JsonConverter<double>
{
    public override double Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) =>
        r.TokenType == JsonTokenType.String ? double.Parse(r.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : r.GetDouble();

    public override void Write(Utf8JsonWriter w, double v, JsonSerializerOptions o)
    {
        if (double.IsFinite(v)) w.WriteNumberValue(Math.Round(v, 2));
        else w.WriteStringValue(double.IsNaN(v) ? "NaN" : v > 0 ? "Infinity" : "-Infinity");
    }
}

public static class Conversao
{
    public static long UnixMs(DateTime t) => new DateTimeOffset(t.ToUniversalTime()).ToUnixTimeMilliseconds();
    public static DateTime Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    public static DetalheAmostra Detalhe(Amostra a) => new(
        a.Cpu.UsoPorNucleoPct.Select(v => Math.Round(v, 1)).ToArray(),
        a.Cpu.FrequenciaPorNucleoMHz.Select(v => Math.Round(v)).ToArray(),
        a.Discos, a.Redes, a.Gpu?.MotivosReducaoClock ?? [], a.Sensores,
        a.Etw?.Discos, a.Etw?.DpcMaxDriver, a.Etw?.IsrMaxDriver, a.TotalProcessos);

    public static ProcessoCompacto Compacto(AmostraProcesso p) =>
        new(p.Pid, p.Nome, p.Tipo, Math.Round(p.CpuPct, 2), Math.Round(p.MemoriaPrivadaMB, 1), Math.Round(p.LeituraEsBs), Math.Round(p.EscritaEsBs), Math.Round(p.FalhasDurasSeg));

    /// <summary>Processos que valem guardar na janela de um evento: todos com atividade + os maiores em memória.</summary>
    public static List<ProcessoCompacto> ProcessosRelevantes(Amostra a) =>
        a.Processos.Where(p => p.CpuPct >= 0.1 || p.LeituraEsBs + p.EscritaEsBs >= 64 * 1024 || p.FalhasDurasSeg >= 10)
            .Concat(a.Processos.OrderByDescending(p => p.MemoriaPrivadaMB).Take(20))
            .DistinctBy(p => p.Pid).Select(Compacto).ToList();

    public static string ParaJson<T>(T valor) => JsonSerializer.Serialize(valor, typeof(T), JsonNucleo.Default);
}
