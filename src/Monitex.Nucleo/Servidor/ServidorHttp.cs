using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monitex.Nucleo.Analise;
using Monitex.Nucleo.Armazenamento;
using Monitex.Nucleo.Coleta;

namespace Monitex.Nucleo.Servidor;

/// <summary>
/// API JSON + arquivos da interface, apenas em localhost (HttpListener / http.sys, sem ASP.NET).
/// Segurança: só aceita Host = localhost/127.0.0.1 (anti DNS-rebinding), nenhum cabeçalho CORS
/// (outros sites não leem as respostas) e POST exige o cabeçalho X-Monitex (força preflight, que recusamos).
/// </summary>
public sealed class ServidorHttp : IDisposable
{
    public const string CabecalhoAgente = "X-Monitex";

    private readonly HttpListener _listener = new();
    private readonly Motor _motor;
    private readonly string _pastaWeb;
    private readonly int _porta;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public ServidorHttp(Motor motor, int porta, string pastaWeb)
    {
        _motor = motor;
        _porta = porta;
        _pastaWeb = Path.GetFullPath(pastaWeb);
        _listener.Prefixes.Add($"http://127.0.0.1:{porta}/");
        _listener.Prefixes.Add($"http://localhost:{porta}/");
    }

    public void Iniciar()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { break; }
                _ = Task.Run(() => Atender(ctx));
            }
        });
        Log.Info($"interface em http://localhost:{_porta}/");
    }

    public static bool HostPermitido(string? host, int porta) =>
        host is not null && (host.Equals($"localhost:{porta}", StringComparison.OrdinalIgnoreCase) || host == $"127.0.0.1:{porta}");

    private void Atender(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        try
        {
            resp.Headers["X-Content-Type-Options"] = "nosniff";
            resp.Headers["Referrer-Policy"] = "no-referrer";
            if (!HostPermitido(req.Headers["Host"], _porta)) { Texto(resp, 403, "host não permitido"); return; }

            string caminho = req.Url?.AbsolutePath ?? "/";
            if (caminho.StartsWith("/api/", StringComparison.Ordinal))
            {
                resp.Headers["Cache-Control"] = "no-store";
                if (req.HttpMethod == "POST")
                {
                    if (req.Headers[CabecalhoAgente] is null) { Texto(resp, 403, "cabeçalho ausente"); return; }
                    Post(caminho, req, resp);
                }
                else if (req.HttpMethod == "GET") Get(caminho, req, resp);
                else Texto(resp, 405, "método não permitido");
                return;
            }
            if (req.HttpMethod != "GET") { Texto(resp, 405, "método não permitido"); return; }
            Arquivo(caminho, resp);
        }
        catch (Exception e)
        {
            Log.Erro($"HTTP {req.HttpMethod} {req.Url?.AbsolutePath}", e);
            try { Texto(resp, 500, "erro interno"); } catch { }
        }
        finally
        {
            try { resp.Close(); } catch { }
        }
    }

    // ------------------------------------------------------------------ GET

    private void Get(string caminho, HttpListenerRequest req, HttpListenerResponse resp)
    {
        var q = req.QueryString;
        long agora = Conversao.UnixMs(DateTime.Now);
        switch (caminho)
        {
            case "/api/estado": Enviar(resp, Estado()); return;
            case "/api/metricas": Enviar(resp, Metricas.Todas.Select(m => new { m.Chave, m.Nome, m.Unidade })); return;
            case "/api/processos":
                Enviar(resp, (_motor.Ultima?.Processos ?? []).OrderByDescending(p => p.CpuPct).ThenByDescending(p => p.MemoriaPrivadaMB));
                return;
            case "/api/recente":
            {
                int s = Math.Clamp(Int(q["segundos"], 120), 1, 300);
                var chaves = Lista(q["m"]);
                var amostras = _motor.Recentes(s);
                Enviar(resp, new
                {
                    ts = amostras.Select(a => Conversao.UnixMs(a.Instante)),
                    valores = chaves.Where(Metricas.PorChave.ContainsKey).ToDictionary(k => k, k => amostras.Select(a => Metricas.PorChave[k].Extrair(a))),
                });
                return;
            }
            case "/api/serie":
            {
                long de = Long(q["de"], agora - 3600_000), ate = Long(q["ate"], agora);
                var serie = _motor.Banco.ConsultarSerie(de, ate, Lista(q["m"]), Math.Clamp(Int(q["pontos"], 600), 10, 3000), q["agg"] != "med");
                Enviar(resp, serie);
                return;
            }
            case "/api/eventos":
            {
                long de = Long(q["de"], agora - 7 * 86400_000L), ate = Long(q["ate"], agora);
                Enviar(resp, new
                {
                    eventos = _motor.Banco.ConsultarEventos(de, ate, q["categoria"]),
                    emAndamento = _motor.EventosAbertos().Select(e => new
                    {
                        tipo = e.Tipo.ToString(), categoria = e.Categoria.ToString(), e.Titulo, e.Descricao,
                        inicio = Conversao.UnixMs(e.Inicio), fim = e.Fim is { } f ? Conversao.UnixMs(f) : (long?)null, e.Processo,
                    }),
                });
                return;
            }
            case "/api/momento":
            {
                long ts = Long(q["ts"], agora);
                var m = _motor.Banco.ConsultarMomento(ts);
                Enviar(resp, new
                {
                    ts = m.Ts, metricas = m.Metricas, detalhe = Bruto(m.DetalheJson), tsProcessos = m.TsProcessos, processos = m.Processos,
                    eventos = _motor.Banco.ConsultarEventos(ts - 120_000, ts + 120_000),
                });
                return;
            }
        }
        if (caminho.StartsWith("/api/eventos/", StringComparison.Ordinal) && long.TryParse(caminho["/api/eventos/".Length..], out long id))
        {
            var e = _motor.Banco.ConsultarEvento(id);
            if (e is null) { Texto(resp, 404, "evento não encontrado"); return; }
            Enviar(resp, new { evento = e.Value.Evento, diagnostico = Bruto(e.Value.DiagnosticoJson), janela = e.Value.JanelaJson.Select(Bruto) });
            return;
        }
        Texto(resp, 404, "rota não encontrada");
    }

    private object Estado()
    {
        var a = _motor.Ultima;
        var est = _motor.Banco.Estatisticas();
        return new
        {
            agora = Conversao.UnixMs(DateTime.Now),
            iniciadoEm = Conversao.UnixMs(_motor.IniciadoEm),
            admin = Environment.IsPrivilegedProcess,
            maquina = Environment.MachineName,
            fontes = _motor.Fontes,
            consumo = _motor.Consumo,
            banco = new { tamanhoBytes = _motor.Banco.TamanhoBytes(), primeira = est.Primeira, ultima = est.Ultima, est.Amostras, est.Eventos, descartados = _motor.Banco.ItensDescartados },
            amostra = a is null ? null : new
            {
                ts = Conversao.UnixMs(a.Instante), metricas = Metricas.Extrair(a), a.Cpu, a.Memoria, a.Discos, a.Redes, a.Gpu, a.Sensores, a.Etw, a.Latencia, a.TotalProcessos,
            },
            emAndamento = _motor.EventosAbertos().Count,
            configuracao = new
            {
                atalho = _motor.Config.Atalho,
                diasDetalhado = (_motor.Config.Retencao ?? new PoliticaRetencao()).DiasDetalhado,
                diasResumo = (_motor.Config.Retencao ?? new PoliticaRetencao()).DiasResumo,
            },
        };
    }

    // ------------------------------------------------------------------ POST (agente)

    private sealed record JanelaDto(int Pid, string? Processo, string? Titulo);
    private sealed record RelatorioJanelasDto(List<JanelaDto>? Janelas);

    private void Post(string caminho, HttpListenerRequest req, HttpListenerResponse resp)
    {
        if (req.ContentLength64 > 64 * 1024) { Texto(resp, 413, "corpo grande demais"); return; }
        string corpo;
        using (var r = new StreamReader(req.InputStream, Encoding.UTF8)) corpo = r.ReadToEnd();
        switch (caminho)
        {
            case "/api/agente/marcacao":
                _motor.Detector.SinalMarcacao(DateTime.Now);
                Enviar(resp, new { ok = true });
                return;
            case "/api/agente/janelas":
                var dto = JsonSerializer.Deserialize<RelatorioJanelasDto>(string.IsNullOrWhiteSpace(corpo) ? "{}" : corpo, Json);
                var janelas = (dto?.Janelas ?? []).Take(50)
                    .Select(j => new JanelaTravada(j.Pid, Cortar(j.Processo ?? "?", 100), Cortar(j.Titulo ?? "", 200))).ToList();
                _motor.Detector.SinalJanelas(DateTime.Now, janelas);
                Enviar(resp, new { ok = true });
                return;
        }
        Texto(resp, 404, "rota não encontrada");
    }

    // ------------------------------------------------------------------ arquivos estáticos

    private static readonly Dictionary<string, string> Tipos = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".svg"] = "image/svg+xml", [".png"] = "image/png", [".ico"] = "image/x-icon", [".json"] = "application/json",
    };

    private void Arquivo(string caminho, HttpListenerResponse resp)
    {
        string relativo = caminho == "/" ? "index.html" : Uri.UnescapeDataString(caminho.TrimStart('/'));
        string completo = Path.GetFullPath(Path.Combine(_pastaWeb, relativo));
        // Anti path traversal: o arquivo tem que estar dentro da pasta web.
        if (!completo.StartsWith(_pastaWeb + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(completo))
        { Texto(resp, 404, "não encontrado"); return; }
        resp.ContentType = Tipos.GetValueOrDefault(Path.GetExtension(completo), "application/octet-stream");
        resp.Headers["Cache-Control"] = "no-cache";
        if (completo.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            resp.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'";
        var bytes = File.ReadAllBytes(completo);
        resp.ContentLength64 = bytes.Length;
        resp.OutputStream.Write(bytes);
    }

    // ------------------------------------------------------------------ auxiliares

    private static void Enviar(HttpListenerResponse resp, object? valor)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(valor, Json);
        resp.StatusCode = 200;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        resp.OutputStream.Write(bytes);
    }

    private static void Texto(HttpListenerResponse resp, int status, string msg)
    {
        var bytes = Encoding.UTF8.GetBytes(msg);
        resp.StatusCode = status;
        resp.ContentType = "text/plain; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        resp.OutputStream.Write(bytes);
    }

    private static JsonNode? Bruto(string? json) => json is null ? null : JsonNode.Parse(json);
    private static int Int(string? s, int padrao) => int.TryParse(s, out int v) ? v : padrao;
    private static long Long(string? s, long padrao) => long.TryParse(s, out long v) ? v : padrao;
    private static List<string> Lista(string? s) => (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    private static string Cortar(string s, int n) => s.Length <= n ? s : s[..n];

    public void Dispose()
    {
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
