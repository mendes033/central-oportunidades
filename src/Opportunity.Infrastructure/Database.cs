using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Opportunity.Infrastructure;

public static class SqlExt
{
    public static SqliteCommand Cmd(this SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static int Exec(this SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        using var cmd = c.Cmd(sql, ps);
        return cmd.ExecuteNonQuery();
    }

    public static object? Scalar(this SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        using var cmd = c.Cmd(sql, ps);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public static List<T> Query<T>(this SqliteConnection c, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] ps)
    {
        using var cmd = c.Cmd(sql, ps);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    public static T Tx<T>(this SqliteConnection c, Func<T> body)
    {
        c.Exec("BEGIN IMMEDIATE");
        try
        {
            var v = body();
            c.Exec("COMMIT");
            return v;
        }
        catch
        {
            try { c.Exec("ROLLBACK"); } catch { /* conexão já revertida */ }
            throw;
        }
    }

    public static string? Str(this SqliteDataReader r, string col)
    {
        int i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    public static long Lng(this SqliteDataReader r, string col) => r.GetInt64(r.GetOrdinal(col));

    public static int Int(this SqliteDataReader r, string col) => r.GetInt32(r.GetOrdinal(col));

    public static decimal? Dec(this SqliteDataReader r, string col)
    {
        int i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : (decimal)r.GetDouble(i);
    }

    public static DateTimeOffset? Date(this SqliteDataReader r, string col)
    {
        var s = r.Str(col);
        return s is null ? null : DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    public static string Iso(DateTimeOffset d) => d.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}

/// <summary>Abre conexões SQLite e aplica migrações (PRAGMA user_version).</summary>
public sealed class Database
{
    readonly string _cs;
    public string Path { get; }

    public Database(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Private }.ToString();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        c.Exec("PRAGMA foreign_keys=ON");
        c.Exec("PRAGMA busy_timeout=5000");
        return c;
    }

    static readonly string[] Migrations =
    [
        // v1
        """
        CREATE TABLE profiles(
          id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, description TEXT NOT NULL DEFAULT '',
          params_json TEXT NOT NULL, budget_total REAL, sources_json TEXT NOT NULL, frequency_minutes INTEGER NOT NULL,
          paused INTEGER NOT NULL DEFAULT 0, ai_provider TEXT NOT NULL DEFAULT 'inherit', ai_model TEXT, origin_json TEXT,
          created_at TEXT NOT NULL, updated_at TEXT NOT NULL, next_run_at TEXT, last_run_at TEXT);
        CREATE TABLE runs(
          id INTEGER PRIMARY KEY AUTOINCREMENT, profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
          kind TEXT NOT NULL, status TEXT NOT NULL, created_at TEXT NOT NULL, started_at TEXT, finished_at TEXT,
          summary TEXT, source_status_json TEXT, error TEXT);
        CREATE UNIQUE INDEX ux_runs_pending ON runs(profile_id) WHERE status='pending';
        CREATE UNIQUE INDEX ux_runs_running ON runs(profile_id) WHERE status='running';
        CREATE TABLE listings(
          id INTEGER PRIMARY KEY AUTOINCREMENT, source TEXT NOT NULL, source_id TEXT NOT NULL, url TEXT,
          first_seen_at TEXT NOT NULL, UNIQUE(source, source_id));
        CREATE TABLE listing_versions(
          id INTEGER PRIMARY KEY AUTOINCREMENT, listing_id INTEGER NOT NULL REFERENCES listings(id) ON DELETE CASCADE,
          collected_at TEXT NOT NULL, title TEXT NOT NULL, price REAL, location TEXT, description TEXT,
          image_urls_json TEXT NOT NULL DEFAULT '[]', raw_json TEXT, content_hash TEXT NOT NULL);
        CREATE INDEX ix_versions_listing ON listing_versions(listing_id, id);
        CREATE TABLE price_history(
          id INTEGER PRIMARY KEY AUTOINCREMENT, listing_id INTEGER NOT NULL REFERENCES listings(id) ON DELETE CASCADE,
          observed_at TEXT NOT NULL, price REAL NOT NULL);
        CREATE TABLE profile_listings(
          profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
          listing_id INTEGER NOT NULL REFERENCES listings(id) ON DELETE CASCADE,
          state TEXT NOT NULL DEFAULT 'new', first_seen_at TEXT NOT NULL, last_seen_at TEXT NOT NULL,
          PRIMARY KEY(profile_id, listing_id));
        CREATE TABLE analyses(
          id INTEGER PRIMARY KEY AUTOINCREMENT, profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
          listing_id INTEGER NOT NULL REFERENCES listings(id) ON DELETE CASCADE, listing_version_id INTEGER,
          version INTEGER NOT NULL, created_at TEXT NOT NULL, provider TEXT NOT NULL, model TEXT,
          score REAL, confidence TEXT NOT NULL, result_json TEXT NOT NULL);
        CREATE INDEX ix_analyses ON analyses(profile_id, listing_id, id);
        CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE secrets(name TEXT PRIMARY KEY, blob BLOB NOT NULL);
        """,
        // v2: carimbos para invalidar análises (descarte de comparáveis; instante em que os dados da análise foram lidos)
        """
        ALTER TABLE profile_listings ADD COLUMN state_changed_at TEXT;
        ALTER TABLE analyses ADD COLUMN inputs_at TEXT;
        """,
        // v3: fatos extraídos pela IA (e a chave dos dados que os geraram), reaproveitados em reanálises automáticas
        """
        ALTER TABLE analyses ADD COLUMN facts_key TEXT;
        ALTER TABLE analyses ADD COLUMN facts_json TEXT;
        """,
        // v4: motivo da ocultação automática de resultados indexados claramente irrelevantes (não apaga nada; só tira da visão principal)
        // e instante da última leitura da página do anúncio (evita extrair de novo a cada execução)
        """
        ALTER TABLE profile_listings ADD COLUMN auto_hidden_reason TEXT;
        ALTER TABLE listings ADD COLUMN extracted_at TEXT;
        """,
        // v5: tentativas de leitura da página que não trouxeram dados (página indisponível ou sem o preço que já existia): backoff
        // e limite para não reconsultar (e gastar créditos) indefinidamente os mesmos anúncios
        """
        ALTER TABLE listings ADD COLUMN extract_attempted_at TEXT;
        ALTER TABLE listings ADD COLUMN extract_failures INTEGER NOT NULL DEFAULT 0;
        """,
    ];

    public static int SchemaVersion => Migrations.Length;

    public void Migrate()
    {
        using var c = Open();
        c.Exec("PRAGMA journal_mode=WAL");
        int v = Convert.ToInt32(c.Scalar("PRAGMA user_version") ?? 0);
        for (int i = v; i < Migrations.Length; i++)
        {
            int target = i + 1;
            c.Tx(() =>
            {
                foreach (var stmt in Migrations[i].Split(";\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (stmt.Length > 0) c.Exec(stmt);
                c.Exec($"PRAGMA user_version={target}");
                return 0;
            });
        }
    }

    const int KeepBackups = 20;

    /// <summary>
    /// Backup consistente via VACUUM INTO (arquivo único, sem -wal/-shm), verificado com integrity_check.
    /// Nome único (milissegundos + sufixo se já existir) e retenção dos <see cref="KeepBackups"/> mais recentes em <paramref name="dir"/>.
    /// Ao restaurar um destes arquivos, apague central.db-wal e central.db-shm do banco atual antes de copiá-lo.
    /// </summary>
    public string Backup(string dir)
    {
        Directory.CreateDirectory(dir);
        var stem = $"central-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}";
        var file = System.IO.Path.Combine(dir, stem + ".db");
        for (int i = 2; File.Exists(file); i++) file = System.IO.Path.Combine(dir, $"{stem}-{i}.db");
        using (var c = Open()) c.Exec("VACUUM INTO $p", ("$p", file));
        var problem = VerifyFile(file);
        if (problem is not null)
        {
            try { File.Delete(file); } catch (IOException) { }
            throw new InvalidOperationException("Backup inconsistente: " + problem);
        }
        Prune(dir);
        return file;
    }

    static void Prune(string dir)
    {
        try
        {
            foreach (var old in new DirectoryInfo(dir).GetFiles("central-*.db").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(KeepBackups))
                old.Delete();
        }
        catch (IOException) { /* retenção é best-effort */ }
    }

    /// <summary>Confere um arquivo de banco/backup (somente leitura): integrity_check e versão de esquema conhecida. Retorna o problema ou null.</summary>
    public static string? VerifyFile(string path)
    {
        if (!File.Exists(path)) return "Arquivo não encontrado.";
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            var check = c.Scalar("PRAGMA integrity_check") as string;
            if (check != "ok") return "Verificação de integridade falhou: " + Opportunity.Core.Text.Clean(check, 120);
            int v = Convert.ToInt32(c.Scalar("PRAGMA user_version") ?? 0);
            if (v < 1) return "Arquivo não é um banco da Central de Oportunidades.";
            if (v > SchemaVersion) return $"Backup de versão mais nova do esquema ({v}); instale a versão correspondente do app antes de restaurar.";
            return null;
        }
        catch (SqliteException ex) { return "Banco ilegível: " + Opportunity.Core.Text.Clean(ex.Message, 120); }
    }
}
