using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Monitex.Nucleo.Analise;
using Monitex.Nucleo.Coleta;

namespace Monitex.Nucleo.Armazenamento;

public sealed record PoliticaRetencao(int DiasDetalhado = 7, int DiasResumo = 90);

public sealed record EventoSalvo(long Id, long Inicio, long? Fim, string Tipo, string Categoria, string Titulo, string Descricao,
    double ValorPico, int? Pid, string? Processo, int? Confianca, string? NivelConfianca, string? Resumo);

public sealed record Serie(long[] Ts, Dictionary<string, double?[]> Valores, string Fonte);

/// <summary>
/// Banco SQLite local. Gravações vão para uma fila e são aplicadas por uma thread própria
/// em transações (lote a cada ~15 s), para que a coleta NUNCA espere pelo disco.
/// Leituras abrem conexões próprias (modo WAL permite ler enquanto grava).
/// </summary>
public sealed class Banco : IDisposable
{
    private static readonly string[] Colunas = Metricas.Todas.Select(m => m.Chave).ToArray();

    private readonly string _cs;
    private readonly BlockingCollection<Action<SqliteConnection, SqliteTransaction>> _fila = new(boundedCapacity: 10_000);
    private readonly Thread _gravador;
    private readonly TimeSpan _intervaloLote;
    private readonly ManualResetEventSlim _parando = new();
    public string Caminho { get; }
    public long ItensDescartados { get; private set; }

    public Banco(string caminho, TimeSpan? intervaloLote = null)
    {
        Caminho = caminho;
        _intervaloLote = intervaloLote ?? TimeSpan.FromSeconds(15);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(caminho))!);
        _cs = new SqliteConnectionStringBuilder { DataSource = caminho, Pooling = true }.ToString();
        CriarEsquema();
        _gravador = new Thread(LacoGravacao) { IsBackground = true, Name = "Monitex-Gravador", Priority = ThreadPriority.BelowNormal };
        _gravador.Start();
    }

    public SqliteConnection Abrir()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    private void CriarEsquema()
    {
        using var c = Abrir();
        string metricas = string.Join(", ", Colunas.Select(k => $"{k} REAL"));
        string resumo = string.Join(", ", Colunas.SelectMany(k => new[] { $"{k}_med REAL", $"{k}_max REAL", $"{k}_min REAL" }));
        Executar(c, $"""
            PRAGMA auto_vacuum=INCREMENTAL;
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS meta(chave TEXT PRIMARY KEY, valor TEXT);
            CREATE TABLE IF NOT EXISTS amostras(ts INTEGER PRIMARY KEY, {metricas}, detalhe TEXT);
            CREATE TABLE IF NOT EXISTS processos(ts INTEGER NOT NULL, pid INTEGER, nome TEXT, tipo TEXT, cpu REAL, mem_mb REAL, es_leit_bs REAL, es_escr_bs REAL, falhas_s REAL);
            CREATE INDEX IF NOT EXISTS ix_processos_ts ON processos(ts);
            CREATE TABLE IF NOT EXISTS resumo_minuto(ts INTEGER PRIMARY KEY, amostras INTEGER, {resumo});
            CREATE TABLE IF NOT EXISTS eventos(id INTEGER PRIMARY KEY AUTOINCREMENT, inicio INTEGER NOT NULL, fim INTEGER, tipo TEXT, categoria TEXT,
                titulo TEXT, descricao TEXT, valor_pico REAL, pid INTEGER, processo TEXT, confianca INTEGER, nivel TEXT, resumo TEXT, diagnostico TEXT);
            CREATE INDEX IF NOT EXISTS ix_eventos_inicio ON eventos(inicio);
            CREATE TABLE IF NOT EXISTS evento_janela(evento_id INTEGER NOT NULL, ts INTEGER NOT NULL, dados TEXT, PRIMARY KEY(evento_id, ts));
            INSERT OR IGNORE INTO meta VALUES('versao_esquema', '1');
            """);
        // Migração simples: métricas novas viram colunas novas (nunca removemos colunas).
        var existentes = new HashSet<string>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(amostras)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) existentes.Add(r.GetString(1));
        }
        foreach (var k in Colunas.Where(k => !existentes.Contains(k)))
        {
            Executar(c, $"ALTER TABLE amostras ADD COLUMN {k} REAL");
            foreach (var s in new[] { "med", "max", "min" }) Executar(c, $"ALTER TABLE resumo_minuto ADD COLUMN {k}_{s} REAL");
        }
    }

    private static void Executar(SqliteConnection c, string sql, SqliteTransaction? t = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ gravação (assíncrona)

    private void Enfileirar(Action<SqliteConnection, SqliteTransaction> acao)
    {
        // Fila cheia = disco travado há muito tempo. Descartar é melhor que travar a coleta.
        if (!_fila.TryAdd(acao)) ItensDescartados++;
    }

    private void LacoGravacao()
    {
        using var c = Abrir();
        var lote = new List<Action<SqliteConnection, SqliteTransaction>>();
        while (!_fila.IsCompleted)
        {
            if (_fila.TryTake(out var primeiro, _intervaloLote)) lote.Add(primeiro);
            while (lote.Count < 500 && _fila.TryTake(out var outro)) lote.Add(outro);
            if (lote.Count == 0) continue;
            try
            {
                using var t = c.BeginTransaction();
                foreach (var a in lote) a(c, t);
                t.Commit();
            }
            catch (Exception e) { Log.Erro("gravação no banco falhou", e); }
            lote.Clear();
            if (!_fila.IsCompleted) _parando.Wait(_intervaloLote); // acumula o próximo lote (interrompido no encerramento)
        }
    }

    /// <summary>Espera a fila esvaziar (testes / encerramento).</summary>
    public void Descarregar(TimeSpan limite)
    {
        var fim = DateTime.UtcNow + limite;
        while (_fila.Count > 0 && DateTime.UtcNow < fim) Thread.Sleep(20);
    }

    /// <param name="comDetalhe">
    /// O detalhe (por núcleo/disco/sensor) é gravado a cada poucos segundos, não em todos: mediu-se que ele
    /// era ~70% do banco. As janelas dos eventos guardam o detalhe de TODOS os segundos (vêm da memória).
    /// </param>
    public void GravarAmostra(Amostra a, bool comDetalhe = true)
    {
        long ts = Conversao.UnixMs(a.Instante);
        var valores = Metricas.Extrair(a);
        string? detalhe = comDetalhe ? Conversao.ParaJson(Conversao.Detalhe(a)) : null;
        Enfileirar((c, t) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = $"INSERT OR REPLACE INTO amostras(ts, {string.Join(", ", Colunas)}, detalhe) VALUES($ts, {string.Join(", ", Colunas.Select(k => "$" + k))}, $d)";
            cmd.Parameters.AddWithValue("$ts", ts);
            foreach (var k in Colunas) cmd.Parameters.AddWithValue("$" + k, (object?)valores[k] ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$d", (object?)detalhe ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        });
    }

    public void GravarProcessos(DateTime instante, IReadOnlyList<ProcessoCompacto> processos)
    {
        long ts = Conversao.UnixMs(instante);
        Enfileirar((c, t) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = "INSERT INTO processos VALUES($ts,$pid,$nome,$tipo,$cpu,$mem,$l,$e,$f)";
            var ps = new[] { "$ts", "$pid", "$nome", "$tipo", "$cpu", "$mem", "$l", "$e", "$f" }.Select(n => cmd.Parameters.Add(new SqliteParameter(n, null))).ToArray();
            foreach (var p in processos)
            {
                ps[0].Value = ts; ps[1].Value = p.Pid; ps[2].Value = p.Nome; ps[3].Value = (object?)p.Tipo ?? DBNull.Value;
                ps[4].Value = p.Cpu; ps[5].Value = p.Mem; ps[6].Value = p.EsL; ps[7].Value = p.EsE; ps[8].Value = p.Falhas;
                cmd.ExecuteNonQuery();
            }
        });
    }

    public void GravarResumoMinuto(DateTime minuto, IReadOnlyList<Dictionary<string, double?>> amostras)
    {
        if (amostras.Count == 0) return;
        long ts = Conversao.UnixMs(minuto);
        var cols = new List<string>(); var vals = new List<object>();
        foreach (var k in Colunas)
        {
            var v = amostras.Select(x => x[k]).OfType<double>().ToList();
            cols.AddRange([$"{k}_med", $"{k}_max", $"{k}_min"]);
            vals.AddRange(v.Count > 0 ? [v.Average(), v.Max(), v.Min()] : [DBNull.Value, DBNull.Value, DBNull.Value]);
        }
        int n = amostras.Count;
        Enfileirar((c, t) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = $"INSERT OR REPLACE INTO resumo_minuto(ts, amostras, {string.Join(", ", cols)}) VALUES($ts, $n, {string.Join(", ", cols.Select(x => "$" + x))})";
            cmd.Parameters.AddWithValue("$ts", ts);
            cmd.Parameters.AddWithValue("$n", n);
            for (int i = 0; i < cols.Count; i++) cmd.Parameters.AddWithValue("$" + cols[i], vals[i]);
            cmd.ExecuteNonQuery();
        });
    }

    public void GravarEvento(EventoDetectado e, Diagnostico? d, IReadOnlyList<Amostra>? janela)
    {
        string? diag = d is null ? null : Conversao.ParaJson(d);
        var principal = d?.Hipoteses.FirstOrDefault();
        var linhasJanela = janela?.Select(a => (Conversao.UnixMs(a.Instante),
            Conversao.ParaJson(new JanelaAmostraJson(Conversao.UnixMs(a.Instante), Metricas.Extrair(a), Conversao.ProcessosRelevantes(a), Conversao.Detalhe(a))))).ToList();
        Enfileirar((c, t) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = t;
            cmd.CommandText = """
                INSERT INTO eventos(inicio, fim, tipo, categoria, titulo, descricao, valor_pico, pid, processo, confianca, nivel, resumo, diagnostico)
                VALUES($i,$f,$tipo,$cat,$tit,$desc,$pico,$pid,$proc,$conf,$nivel,$res,$diag); SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$i", Conversao.UnixMs(e.Inicio));
            cmd.Parameters.AddWithValue("$f", e.Fim is { } f ? Conversao.UnixMs(f) : DBNull.Value);
            cmd.Parameters.AddWithValue("$tipo", e.Tipo.ToString());
            cmd.Parameters.AddWithValue("$cat", e.Categoria.ToString());
            cmd.Parameters.AddWithValue("$tit", e.Titulo);
            cmd.Parameters.AddWithValue("$desc", e.Descricao);
            cmd.Parameters.AddWithValue("$pico", e.ValorPico);
            cmd.Parameters.AddWithValue("$pid", (object?)e.Pid ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$proc", (object?)e.Processo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$conf", principal is { Codigo: not "nenhuma" } ? principal.Confianca : DBNull.Value);
            cmd.Parameters.AddWithValue("$nivel", (object?)principal?.NivelConfianca ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$res", (object?)d?.Resumo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$diag", (object?)diag ?? DBNull.Value);
            long id = (long)cmd.ExecuteScalar()!;
            if (linhasJanela is null) return;
            using var j = c.CreateCommand();
            j.Transaction = t;
            j.CommandText = "INSERT OR REPLACE INTO evento_janela VALUES($id,$ts,$d)";
            var pId = j.Parameters.Add(new SqliteParameter("$id", id));
            var pTs = j.Parameters.Add(new SqliteParameter("$ts", null));
            var pD = j.Parameters.Add(new SqliteParameter("$d", null));
            foreach (var (ts, dados) in linhasJanela) { pTs.Value = ts; pD.Value = dados; j.ExecuteNonQuery(); }
        });
    }

    /// <summary>Apaga dados fora da política de retenção. Eventos (e suas janelas) são mantidos para sempre.</summary>
    public void AplicarRetencao(DateTime agora, PoliticaRetencao p)
    {
        long limDet = Conversao.UnixMs(agora.AddDays(-p.DiasDetalhado));
        long limRes = Conversao.UnixMs(agora.AddDays(-p.DiasResumo));
        Enfileirar((c, t) =>
        {
            Executar(c, $"DELETE FROM amostras WHERE ts < {limDet}", t);
            Executar(c, $"DELETE FROM processos WHERE ts < {limDet}", t);
            Executar(c, $"DELETE FROM resumo_minuto WHERE ts < {limRes}", t);
        });
        // VACUUM incremental fora de transação: devolve ao disco o espaço das linhas apagadas.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(_intervaloLote * 2);
            try { using var c = Abrir(); Executar(c, "PRAGMA incremental_vacuum(2000)"); } catch (Exception e) { Log.Erro("incremental_vacuum", e); }
        });
    }

    // ------------------------------------------------------------------ consultas

    public long TamanhoBytes()
    {
        long t = 0;
        foreach (var sufixo in new[] { "", "-wal", "-shm" })
            if (File.Exists(Caminho + sufixo)) t += new FileInfo(Caminho + sufixo).Length;
        return t;
    }

    /// <summary>
    /// Série temporal reduzida a no máximo <paramref name="maxPontos"/> pontos. Até 6 h usa
    /// as amostras de 1 s (agregadas por bucket: máximo, para não esconder picos);
    /// acima disso usa os resumos por minuto.
    /// </summary>
    public Serie ConsultarSerie(long de, long ate, IReadOnlyList<string> chaves, int maxPontos = 600, bool usarMaximo = true)
    {
        chaves = chaves.Where(Metricas.PorChave.ContainsKey).Distinct().ToList();
        if (chaves.Count == 0 || ate <= de) return new Serie([], new(), "vazio");
        bool resumo = ate - de > 6 * 3600_000L;
        string tabela = resumo ? "resumo_minuto" : "amostras";
        long passoMin = resumo ? 60_000 : 1000;
        long bucket = Math.Max(passoMin, (ate - de) / Math.Max(maxPontos, 1));
        string agg = usarMaximo ? "MAX" : "AVG";
        string cols = string.Join(", ", chaves.Select(k => resumo ? $"{agg}({k}_{(usarMaximo ? "max" : "med")})" : $"{agg}({k})"));

        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT (ts / $b) * $b AS t, {cols} FROM {tabela} WHERE ts >= $de AND ts <= $ate GROUP BY t ORDER BY t";
        cmd.Parameters.AddWithValue("$b", bucket);
        cmd.Parameters.AddWithValue("$de", de);
        cmd.Parameters.AddWithValue("$ate", ate);
        var ts = new List<long>();
        var vals = chaves.ToDictionary(k => k, _ => new List<double?>());
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            ts.Add(r.GetInt64(0));
            for (int i = 0; i < chaves.Count; i++) vals[chaves[i]].Add(r.IsDBNull(i + 1) ? null : r.GetDouble(i + 1));
        }
        return new Serie(ts.ToArray(), vals.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()), resumo ? "resumo por minuto" : $"amostras de 1 s (bucket {bucket / 1000} s)");
    }

    public List<EventoSalvo> ConsultarEventos(long de, long ate, string? categoria = null, int limite = 500)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, inicio, fim, tipo, categoria, titulo, descricao, valor_pico, pid, processo, confianca, nivel, resumo
            FROM eventos WHERE inicio <= $ate AND COALESCE(fim, inicio) >= $de AND ($cat IS NULL OR categoria = $cat)
            ORDER BY inicio DESC LIMIT $lim
            """;
        cmd.Parameters.AddWithValue("$de", de);
        cmd.Parameters.AddWithValue("$ate", ate);
        cmd.Parameters.AddWithValue("$cat", (object?)categoria ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lim", limite);
        var lista = new List<EventoSalvo>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) lista.Add(LerEvento(r));
        return lista;
    }

    public (EventoSalvo Evento, string? DiagnosticoJson, List<string> JanelaJson)? ConsultarEvento(long id)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, inicio, fim, tipo, categoria, titulo, descricao, valor_pico, pid, processo, confianca, nivel, resumo, diagnostico FROM eventos WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        EventoSalvo e; string? diag;
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return null;
            e = LerEvento(r);
            diag = r.IsDBNull(13) ? null : r.GetString(13);
        }
        using var j = c.CreateCommand();
        j.CommandText = "SELECT dados FROM evento_janela WHERE evento_id = $id ORDER BY ts";
        j.Parameters.AddWithValue("$id", id);
        var janela = new List<string>();
        using (var r = j.ExecuteReader()) while (r.Read()) janela.Add(r.GetString(0));
        return (e, diag, janela);
    }

    /// <summary>O que acontecia num instante: amostra mais próxima (±5 s) e processos mais próximos (±10 s).</summary>
    public (long? Ts, Dictionary<string, double?> Metricas, string? DetalheJson, long? TsProcessos, List<ProcessoCompacto> Processos) ConsultarMomento(long ts)
    {
        using var c = Abrir();
        var metricas = new Dictionary<string, double?>();
        long? tsAmostra = null; string? detalhe = null;
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"SELECT ts, {string.Join(", ", Colunas)}, detalhe FROM amostras WHERE ts BETWEEN $a AND $b ORDER BY ABS(ts - $t) LIMIT 1";
            cmd.Parameters.AddWithValue("$a", ts - 5000); cmd.Parameters.AddWithValue("$b", ts + 5000); cmd.Parameters.AddWithValue("$t", ts);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                tsAmostra = r.GetInt64(0);
                for (int i = 0; i < Colunas.Length; i++) metricas[Colunas[i]] = r.IsDBNull(i + 1) ? null : r.GetDouble(i + 1);
                detalhe = r.IsDBNull(Colunas.Length + 1) ? null : r.GetString(Colunas.Length + 1);
            }
        }
        if (detalhe is null && tsAmostra is not null)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT detalhe FROM amostras WHERE ts BETWEEN $a AND $b AND detalhe IS NOT NULL ORDER BY ABS(ts - $t) LIMIT 1";
            cmd.Parameters.AddWithValue("$a", ts - 6000); cmd.Parameters.AddWithValue("$b", ts + 6000); cmd.Parameters.AddWithValue("$t", ts);
            detalhe = cmd.ExecuteScalar() as string;
        }
        long? tsProc = null;
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT ts FROM processos WHERE ts BETWEEN $a AND $b ORDER BY ABS(ts - $t) LIMIT 1";
            cmd.Parameters.AddWithValue("$a", ts - 10000); cmd.Parameters.AddWithValue("$b", ts + 10000); cmd.Parameters.AddWithValue("$t", ts);
            if (cmd.ExecuteScalar() is long x) tsProc = x;
        }
        var processos = new List<ProcessoCompacto>();
        if (tsProc is not null)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT pid, nome, tipo, cpu, mem_mb, es_leit_bs, es_escr_bs, falhas_s FROM processos WHERE ts = $t ORDER BY cpu DESC";
            cmd.Parameters.AddWithValue("$t", tsProc);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                processos.Add(new ProcessoCompacto(r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                    r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7)));
        }
        return (tsAmostra, metricas, detalhe, tsProc, processos);
    }

    public (long? Primeira, long? Ultima, long Amostras, long Eventos) Estatisticas()
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT MIN(ts), MAX(ts), COUNT(*), (SELECT COUNT(*) FROM eventos) FROM amostras";
        using var r = cmd.ExecuteReader();
        r.Read();
        return (r.IsDBNull(0) ? null : r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));
    }

    private static EventoSalvo LerEvento(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
        r.GetDouble(7), r.IsDBNull(8) ? null : r.GetInt32(8), r.IsDBNull(9) ? null : r.GetString(9),
        r.IsDBNull(10) ? null : r.GetInt32(10), r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? null : r.GetString(12));

    public void Dispose()
    {
        _fila.CompleteAdding();
        _parando.Set();
        _gravador.Join(TimeSpan.FromSeconds(30));
        SqliteConnection.ClearAllPools();
    }
}
