using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Opportunity.Core;

namespace Opportunity.Infrastructure;

public sealed record ListingInput(string Source, string SourceId, string? Url, string Title, decimal? Price,
    string? Location, string? Description, List<string> ImageUrls, string? RawJson);

public sealed record UpsertResult(long ListingId, bool IsNew, bool Changed, bool PriceChanged, long VersionId);

public sealed record RunRow(long Id, long ProfileId, string Kind, string Status);

/// <summary>Toda a persistência. Cada método abre sua própria conexão (pool do SQLite).</summary>
public sealed class Store
{
    readonly Database _db;
    public Store(Database db) => _db = db;

    static string Now() => SqlExt.Iso(DateTimeOffset.UtcNow);

    // ---------- perfis ----------

    public List<ProfileDto> ListProfiles()
    {
        using var c = _db.Open();
        return c.Query("SELECT * FROM profiles ORDER BY id", r => Hydrate(c, r));
    }

    public ProfileDto? GetProfile(long id)
    {
        using var c = _db.Open();
        return c.Query("SELECT * FROM profiles WHERE id=$id", r => Hydrate(c, r), ("$id", id)).FirstOrDefault();
    }

    ProfileDto Hydrate(SqliteConnection c, SqliteDataReader r)
    {
        long id = r.Lng("id");
        // Leitura de contadores e última execução usa outra conexão para não conflitar com o reader aberto.
        using var c2 = _db.Open();
        // Resultados ocultados automaticamente por irrelevância não entram nos totais da visão principal; têm contagem própria.
        var counts = c2.Query(
            "SELECT state, COUNT(*) n FROM profile_listings WHERE profile_id=$p AND auto_hidden_reason IS NULL GROUP BY state",
            x => (x.Str("state")!, x.Int("n")), ("$p", id));
        int hidden = Convert.ToInt32(c2.Scalar("SELECT COUNT(*) FROM profile_listings WHERE profile_id=$p AND auto_hidden_reason IS NOT NULL", ("$p", id)));
        int Count(string s) => counts.Where(k => k.Item1 == s).Sum(k => k.Item2);
        var lastRun = c2.Query("SELECT * FROM runs WHERE profile_id=$p ORDER BY id DESC LIMIT 1", ReadRun, ("$p", id)).FirstOrDefault();
        return new ProfileDto
        {
            Id = id,
            Name = r.Str("name")!,
            Description = r.Str("description") ?? "",
            Params = Json.De<ProfileParamsDto>(r.Str("params_json")) ?? new(),
            BudgetTotal = r.Dec("budget_total"),
            Sources = Json.De<List<string>>(r.Str("sources_json")) ?? ["manual"],
            FrequencyMinutes = r.Int("frequency_minutes"),
            Paused = r.Int("paused") == 1,
            Ai = new AiSelectionDto(r.Str("ai_provider") ?? "inherit", r.Str("ai_model")),
            Origin = Json.De<OriginDto>(r.Str("origin_json")),
            LastRunAt = r.Date("last_run_at"),
            NextRunAt = r.Date("next_run_at"),
            LastRun = lastRun,
            Counts = new ProfileCountsDto(counts.Sum(k => k.Item2), Count("new"), Count("favorite"), Count("discarded"), Count("purchased"), hidden),
        };
    }

    const decimal MaxMoney = 1_000_000_000m;

    public static string? ValidateProfile(ProfileDto p)
    {
        // JSON com null explícito não pode derrubar a validação (500): trata como corpo inválido.
        if (p is null || p.Params is null || p.Sources is null || p.Ai is null || p.Description is null
            || p.Params.Keywords is null || p.Params.MustHave is null || p.Params.NiceToHave is null) return "Corpo do perfil inválido.";
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 120) return "Nome obrigatório (até 120 caracteres).";
        if (p.Description.Length > 4000) return "Descrição muito longa (máx. 4000).";
        if (p.FrequencyMinutes is < 15 or > 60 * 24 * 30) return "Frequência deve ficar entre 15 minutos e 30 dias.";
        if (p.BudgetTotal is < 0 or > MaxMoney) return "Orçamento deve ficar entre 0 e R$ 1.000.000.000.";
        if (p.Params.MinPrice is < 0 or > MaxMoney || p.Params.MaxPrice is < 0 or > MaxMoney) return "Faixa de preço inválida.";
        if (p.Params.MinPrice is { } mn && p.Params.MaxPrice is { } mx && mn > mx) return "Preço mínimo maior que o máximo.";
        if (p.Params.RadiusKm is { } r && !(r >= 0 && r <= 20000)) return "Raio inválido (0 a 20000 km).";
        if (p.Params.Condition is not ("any" or "new" or "used")) return "Condição deve ser any, new ou used.";
        if (p.Params.Location is { Length: > 200 }) return "Local muito longo (máx. 200).";
        if (p.Origin is { } o && (o.Label is null || o.Label.Length > 200 || !new GeoPoint(o.Lat, o.Lon).IsValid)) return "Origem inválida (rótulo até 200 caracteres e coordenadas válidas).";
        if (p.Sources.Count > 10) return "Fontes demais.";
        if (p.Sources.Any(x => x is null || SourceCatalog.Find(x) is null)) return "Fonte desconhecida.";
        if (p.Params.MustHave.Count > 40 || p.Params.NiceToHave.Count > 40 || p.Params.Keywords.Count > 40) return "Listas muito longas.";
        return null;
    }

    static ProfileDto Normalize(ProfileDto p) => p with
    {
        Name = Text.Line(p.Name, 120),
        Description = Text.Clean(p.Description, 4000),
        Params = p.Params with
        {
            Keywords = p.Params.Keywords.Select(x => Text.Clean(x, 100)).Where(x => x.Length > 0).ToList(),
            MustHave = p.Params.MustHave.Select(x => Text.Clean(x, 200)).Where(x => x.Length > 0).ToList(),
            NiceToHave = p.Params.NiceToHave.Select(x => Text.Clean(x, 200)).Where(x => x.Length > 0).ToList(),
            Location = p.Params.Location is null ? null : Text.Clean(p.Params.Location, 200),
        },
        Sources = p.Sources.Select(x => Text.Clean(x, 40)).Where(x => x.Length > 0).Distinct().ToList(),
        Origin = p.Origin is null ? null : p.Origin with { Label = Text.Line(p.Origin.Label, 200) },
    };

    public ProfileDto CreateProfile(ProfileDto input)
    {
        var p = Normalize(input);
        using var c = _db.Open();
        var now = Now();
        var next = SqlExt.Iso(DateTimeOffset.UtcNow.AddMinutes(p.FrequencyMinutes));
        long id = c.Tx(() =>
        {
            c.Exec(@"INSERT INTO profiles(name,description,params_json,budget_total,sources_json,frequency_minutes,paused,ai_provider,ai_model,origin_json,created_at,updated_at,next_run_at)
                     VALUES($n,$d,$p,$b,$s,$f,$pa,$ap,$am,$o,$now,$now,$next)",
                ("$n", p.Name), ("$d", p.Description), ("$p", Json.Ser(p.Params)), ("$b", p.BudgetTotal.HasValue ? (double)p.BudgetTotal.Value : null),
                ("$s", Json.Ser(p.Sources)), ("$f", p.FrequencyMinutes), ("$pa", p.Paused ? 1 : 0), ("$ap", p.Ai.Provider), ("$am", p.Ai.Model),
                ("$o", p.Origin is null ? null : Json.Ser(p.Origin)), ("$now", now), ("$next", p.Paused ? null : next));
            return Convert.ToInt64(c.Scalar("SELECT last_insert_rowid()"));
        });
        return GetProfile(id)!;
    }

    public ProfileDto? UpdateProfile(long id, ProfileDto input)
    {
        var p = Normalize(input);
        var old = GetProfile(id);
        if (old is null) return null;
        // updated_at marca a última mudança que afeta análises (invalida as anteriores). Fontes e frequência não afetam.
        bool affectsAnalysis = old.Name != p.Name || old.Description != p.Description || Json.Ser(old.Params) != Json.Ser(p.Params)
            || old.BudgetTotal != p.BudgetTotal || old.Ai != p.Ai || Json.Ser(old.Origin) != Json.Ser(p.Origin);
        using var c = _db.Open();
        int n = c.Exec(@"UPDATE profiles SET name=$n,description=$d,params_json=$p,budget_total=$b,sources_json=$s,frequency_minutes=$f,
                         ai_provider=$ap,ai_model=$am,origin_json=$o,updated_at=CASE WHEN $chg=1 THEN $now ELSE updated_at END WHERE id=$id",
            ("$n", p.Name), ("$d", p.Description), ("$p", Json.Ser(p.Params)), ("$b", p.BudgetTotal.HasValue ? (double)p.BudgetTotal.Value : null),
            ("$s", Json.Ser(p.Sources)), ("$f", p.FrequencyMinutes), ("$ap", p.Ai.Provider), ("$am", p.Ai.Model),
            ("$o", p.Origin is null ? null : Json.Ser(p.Origin)), ("$chg", affectsAnalysis ? 1 : 0), ("$now", Now()), ("$id", id));
        return n == 0 ? null : GetProfile(id);
    }

    public bool DeleteProfile(long id)
    {
        using var c = _db.Open();
        return c.Exec("DELETE FROM profiles WHERE id=$id", ("$id", id)) > 0;
    }

    public ProfileDto? SetPaused(long id, bool paused)
    {
        using var c = _db.Open();
        int n = c.Tx(() =>
        {
            int changed = c.Exec("UPDATE profiles SET paused=$p, next_run_at = CASE WHEN $p=1 THEN NULL ELSE $next END WHERE id=$id",
                ("$p", paused ? 1 : 0), ("$next", Now()), ("$id", id));
            // Pausar interrompe o trabalho automático: pendentes agendadas/de recuperação/de reanálise são descartadas
            // (a execução em curso termina; "executar agora" e importação continuam permitidos).
            if (paused) c.Exec("DELETE FROM runs WHERE profile_id=$id AND status='pending' AND kind IN (" + AutomaticKinds + ")", ("$id", id));
            return changed;
        });
        return n == 0 ? null : GetProfile(id);
    }

    // ---------- execuções ----------

    static RunDto ReadRun(SqliteDataReader r) => new(
        r.Lng("id"), r.Str("status")!, r.Date("started_at") ?? r.Date("created_at")!.Value, r.Date("finished_at"), r.Str("summary"),
        Json.De<List<SourceStatusDto>>(r.Str("source_status_json")) ?? []);

    public List<RunDto> ListRuns(long profileId)
    {
        using var c = _db.Open();
        return c.Query("SELECT * FROM runs WHERE profile_id=$p ORDER BY id DESC LIMIT 30", ReadRun, ("$p", profileId));
    }

    /// <summary>Execuções automáticas: o agendador cria, e pausar o perfil descarta as pendentes.</summary>
    const string AutomaticKinds = "'scheduled','recovery','reanalysis'";

    /// <summary>
    /// Enfileira uma execução. No máximo uma pendente e uma em curso por perfil (índices únicos parciais).
    /// Com uma execução em curso, só "import" e "reanalysis" enfileiram uma pendente (dados novos que a execução atual pode
    /// não ter visto); repetições reutilizam essa única pendente. Perde-se a corrida para outro enfileirador: tenta de novo.
    /// </summary>
    public RunDto EnqueueRun(long profileId, string kind)
    {
        using var c = _db.Open();
        RunDto? Active() => c.Query(
            @"SELECT * FROM runs WHERE profile_id=$p AND status IN ('pending','running')
              ORDER BY CASE status WHEN 'pending' THEN 0 ELSE 1 END, id DESC LIMIT 1", ReadRun, ("$p", profileId)).FirstOrDefault();
        bool followUp = kind is "import" or "reanalysis";
        // A execução ativa pode terminar entre o SELECT e o INSERT (Active() == null depois de violar o índice): repete.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var existing = Active();
            if (existing is not null && (!followUp || existing.Status == "pending"))
                return existing with { AlreadyActive = true };
            try
            {
                c.Exec("INSERT INTO runs(profile_id,kind,status,created_at) VALUES($p,$k,'pending',$now)", ("$p", profileId), ("$k", kind), ("$now", Now()));
                return c.Query("SELECT * FROM runs WHERE id=last_insert_rowid()", ReadRun).First();
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                var winner = Active();
                if (winner is not null && (!followUp || winner.Status == "pending")) return winner with { AlreadyActive = true };
            }
        }
        throw new InvalidOperationException("Não foi possível enfileirar a execução (concorrência persistente).");
    }

    /// <summary>Pega a próxima execução pendente cujo perfil não está rodando e a marca como em curso.</summary>
    public RunRow? ClaimNextPending()
    {
        using var c = _db.Open();
        return c.Tx(() =>
        {
            var row = c.Query(@"SELECT id, profile_id, kind FROM runs
                                WHERE status='pending' AND profile_id NOT IN (SELECT profile_id FROM runs WHERE status='running')
                                  AND (kind NOT IN (" + AutomaticKinds + @") OR profile_id IN (SELECT id FROM profiles WHERE paused=0))
                                ORDER BY id LIMIT 1",
                r => new RunRow(r.Lng("id"), r.Lng("profile_id"), r.Str("kind")!, "running")).FirstOrDefault();
            if (row is null) return null;
            c.Exec("UPDATE runs SET status='running', started_at=$now WHERE id=$id", ("$now", Now()), ("$id", row.Id));
            return row;
        });
    }

    public void CompleteRun(long runId, string status, string? summary, List<SourceStatusDto> sources, string? error = null)
    {
        using var c = _db.Open();
        c.Tx(() =>
        {
            c.Exec("UPDATE runs SET status=$s, finished_at=$now, summary=$sum, source_status_json=$src, error=$e WHERE id=$id",
                ("$s", status), ("$now", Now()), ("$sum", summary), ("$src", Json.Ser(sources)), ("$e", error), ("$id", runId));
            var pid = Convert.ToInt64(c.Scalar("SELECT profile_id FROM runs WHERE id=$id", ("$id", runId)));
            // Agenda a próxima execução a partir de agora (não acumula execuções perdidas).
            var freq = Convert.ToInt32(c.Scalar("SELECT frequency_minutes FROM profiles WHERE id=$p", ("$p", pid)) ?? 360);
            c.Exec("UPDATE profiles SET last_run_at=$now, next_run_at = CASE WHEN paused=1 THEN NULL WHEN $int=1 THEN next_run_at ELSE $next END WHERE id=$p",
                ("$now", Now()), ("$next", SqlExt.Iso(DateTimeOffset.UtcNow.AddMinutes(freq))), ("$int", status == "interrupted" ? 1 : 0), ("$p", pid));
            return 0;
        });
    }

    /// <summary>
    /// Após reinício: execuções "em curso" ficaram órfãs. Marca como interrompidas e enfileira UMA pendente por perfil ativo.
    /// Perfis cujo horário já passou (máquina desligada) também recebem uma única pendente.
    /// </summary>
    public int RecoverAfterRestart()
    {
        using var c = _db.Open();
        return c.Tx(() =>
        {
            var now = Now();
            var orphanProfiles = c.Query(@"SELECT DISTINCT r.profile_id FROM runs r
                JOIN profiles p ON p.id=r.profile_id WHERE r.status='running' AND p.paused=0",
                r => r.Lng("profile_id"));
            c.Exec("UPDATE runs SET status='interrupted', finished_at=$now, error='Interrompida por reinício do serviço.' WHERE status='running'", ("$now", now));
            int added = 0;
            foreach (var profileId in orphanProfiles)
            {
                added += c.Exec(@"INSERT INTO runs(profile_id,kind,status,created_at)
                    SELECT $p, 'recovery', 'pending', $now WHERE NOT EXISTS
                    (SELECT 1 FROM runs WHERE profile_id=$p AND status='pending')", ("$p", profileId), ("$now", now));
            }
            return added + c.Exec(@"INSERT INTO runs(profile_id,kind,status,created_at)
                            SELECT p.id, 'recovery', 'pending', $now FROM profiles p
                            WHERE p.paused=0 AND p.next_run_at IS NOT NULL AND p.next_run_at <= $now
                              AND NOT EXISTS (SELECT 1 FROM runs r WHERE r.profile_id=p.id AND r.status='pending')", ("$now", now));
        });
    }

    public int EnqueueDue()
    {
        using var c = _db.Open();
        var now = Now();
        return c.Exec(@"INSERT INTO runs(profile_id,kind,status,created_at)
                        SELECT p.id, 'scheduled', 'pending', $now FROM profiles p
                        WHERE p.paused=0 AND p.next_run_at IS NOT NULL AND p.next_run_at <= $now
                          AND NOT EXISTS (SELECT 1 FROM runs r WHERE r.profile_id=p.id AND r.status IN ('pending','running'))", ("$now", now));
    }

    // ---------- anúncios ----------

    static string HashOf(ListingInput i) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{i.Title}|{i.Price}|{i.Location}|{i.Description}"))).ToLowerInvariant();

    /// <summary>
    /// Deduplica por (fonte, id). Guarda cada versão distinta do anúncio e o histórico de preço. Associa ao perfil.
    /// <paramref name="preserveExisting"/>: anúncio já guardado nunca ganha versão nova (importação manual nunca é sobrescrita).
    /// <paramref name="markSeen"/>: falso na releitura de anúncios antigos (backfill), que não foram vistos na busca de agora (não mexe em last_seen_at).
    /// <paramref name="improveIndexed"/> (resultados de busca indexada): se a versão mais recente também é indexada, os dados são
    /// melhorados por <see cref="IndexedMerge.Merge"/> (nunca perde dado já lido da página); se a versão mais recente NÃO é indexada
    /// (importação manual), nada é alterado, mesmo que preserveExisting seja false. O estado do anúncio no perfil nunca muda aqui.
    /// </summary>
    public UpsertResult UpsertListing(long profileId, ListingInput incoming, bool preserveExisting = false, bool improveIndexed = false, bool markSeen = true)
    {
        using var c = _db.Open();
        return c.Tx(() =>
        {
            var i = incoming;
            var now = Now();
            bool isNew = false;
            var existing = c.Scalar("SELECT id FROM listings WHERE source=$s AND source_id=$sid", ("$s", i.Source), ("$sid", i.SourceId));
            long lid;
            if (existing is null)
            {
                c.Exec("INSERT INTO listings(source,source_id,url,first_seen_at) VALUES($s,$sid,$u,$now)",
                    ("$s", i.Source), ("$sid", i.SourceId), ("$u", i.Url), ("$now", now));
                lid = Convert.ToInt64(c.Scalar("SELECT last_insert_rowid()"));
                isNew = true;
            }
            else lid = Convert.ToInt64(existing);

            var last = c.Query("SELECT id, content_hash, price, title, location, description FROM listing_versions WHERE listing_id=$l ORDER BY id DESC LIMIT 1",
                r => (Id: r.Lng("id"), Hash: r.Str("content_hash")!, Price: r.Dec("price"), Title: r.Str("title")!, Location: r.Str("location"), Description: r.Str("description")),
                ("$l", lid)).FirstOrDefault();
            bool keepOld = preserveExisting;
            bool keptPrevious = false; // leitura nova da página sem o preço que já existia: a versão guardada fica inteira
            if (improveIndexed && last.Hash is not null)
            {
                if (IndexedListing.IsIndexed(last.Description))
                {
                    keptPrevious = IndexedMerge.KeepsPrevious(i, last.Price, last.Description);
                    i = IndexedMerge.Merge(i, last.Title, last.Price, last.Location, last.Description);
                    keepOld = false;
                }
                else keepOld = true;
            }
            var hash = HashOf(i);
            bool changed = last.Hash is null || (!keepOld && last.Hash != hash);
            long versionId = last.Hash is null ? 0 : last.Id;
            bool priceChanged = false;
            if (improveIndexed && IndexedListing.HasPageData(incoming.Description) && (last.Hash is null || IndexedListing.IsIndexed(last.Description)))
            {
                if (keptPrevious)
                    // A leitura aconteceu (e custou), mas não confirma a versão guardada: não vira "lida agora"; conta como tentativa sem dado.
                    c.Exec("UPDATE listings SET extract_attempted_at=$now, extract_failures=extract_failures+1 WHERE id=$l", ("$now", now), ("$l", lid));
                else
                    c.Exec("UPDATE listings SET extracted_at=$now, extract_attempted_at=$now, extract_failures=0 WHERE id=$l", ("$now", now), ("$l", lid));
            }
            if (changed)
            {
                c.Exec(@"INSERT INTO listing_versions(listing_id,collected_at,title,price,location,description,image_urls_json,raw_json,content_hash)
                         VALUES($l,$now,$t,$p,$loc,$d,$img,$raw,$h)",
                    ("$l", lid), ("$now", now), ("$t", i.Title), ("$p", i.Price.HasValue ? (double)i.Price.Value : null), ("$loc", i.Location),
                    ("$d", i.Description), ("$img", Json.Ser(i.ImageUrls)), ("$raw", i.RawJson), ("$h", hash));
                versionId = Convert.ToInt64(c.Scalar("SELECT last_insert_rowid()"));
                if (i.Price is { } pr)
                {
                    var lastPrice = c.Scalar("SELECT price FROM price_history WHERE listing_id=$l ORDER BY id DESC LIMIT 1", ("$l", lid));
                    if (lastPrice is null || (decimal)Convert.ToDouble(lastPrice) != pr)
                    {
                        c.Exec("INSERT INTO price_history(listing_id,observed_at,price) VALUES($l,$now,$p)", ("$l", lid), ("$now", now), ("$p", (double)pr));
                        priceChanged = lastPrice is not null;
                    }
                }
            }
            var link = c.Scalar("SELECT 1 FROM profile_listings WHERE profile_id=$p AND listing_id=$l", ("$p", profileId), ("$l", lid));
            if (link is null)
                // state_changed_at: anúncio já existente (de outro perfil) passa a ser comparável deste perfil agora.
                c.Exec("INSERT INTO profile_listings(profile_id,listing_id,state,first_seen_at,last_seen_at,state_changed_at) VALUES($p,$l,'new',$now,$now,$now)",
                    ("$p", profileId), ("$l", lid), ("$now", now));
            else if (markSeen)
                c.Exec("UPDATE profile_listings SET last_seen_at=$now WHERE profile_id=$p AND listing_id=$l", ("$now", now), ("$p", profileId), ("$l", lid));
            return new UpsertResult(lid, isNew, changed, priceChanged, versionId);
        });
    }

    const string ListingSql = @"
        SELECT pl.profile_id, pl.listing_id AS id, pl.state, pl.first_seen_at, pl.last_seen_at, pl.auto_hidden_reason,
               l.source, l.source_id, l.url, v.id AS version_id, v.collected_at, v.title, v.price, v.location, v.description, v.image_urls_json
        FROM profile_listings pl
        JOIN listings l ON l.id = pl.listing_id
        JOIN listing_versions v ON v.id = (SELECT MAX(id) FROM listing_versions WHERE listing_id = l.id)
        WHERE pl.profile_id = $p";

    ListingDto ReadListing(SqliteDataReader r)
    {
        var description = r.Str("description");
        return new()
        {
            Id = r.Lng("id"),
            VersionId = r.Lng("version_id"),
            ProfileId = r.Lng("profile_id"),
            Source = r.Str("source")!,
            SourceId = r.Str("source_id")!,
            Url = r.Str("url"),
            Title = r.Str("title")!,
            Price = r.Dec("price"),
            Location = r.Str("location"),
            Description = description,
            ImageUrls = Json.De<List<string>>(r.Str("image_urls_json")) ?? [],
            CollectedAt = r.Date("collected_at")!.Value,
            FirstSeenAt = r.Date("first_seen_at")!.Value,
            LastSeenAt = r.Date("last_seen_at")!.Value,
            State = r.Str("state")!,
            Indexed = IndexedListing.IsIndexed(description),
            IrrelevantReason = r.Str("auto_hidden_reason"),
        };
    }

    /// <summary>
    /// state: new/favorite/discarded/purchased filtram por estado; "irrelevant" lista os resultados ocultados automaticamente;
    /// "all" devolve tudo (uso interno e API explícita); sem estado, a visão principal: sem descartados e sem ocultados.
    /// </summary>
    public List<ListingDto> GetListings(long profileId, string? state, string sort)
    {
        using var c = _db.Open();
        var sql = ListingSql;
        var ps = new List<(string, object?)> { ("$p", profileId) };
        if (state == "irrelevant") sql += " AND pl.auto_hidden_reason IS NOT NULL";
        else if (!string.IsNullOrEmpty(state) && state != "all") { sql += " AND pl.state=$s AND pl.auto_hidden_reason IS NULL"; ps.Add(("$s", state)); }
        else if (state != "all") sql += " AND pl.state <> 'discarded' AND pl.auto_hidden_reason IS NULL";
        var items = c.Query(sql, ReadListing, ps.ToArray());
        return Decorate(c, profileId, items, sort);
    }

    public ListingDto? GetListing(long profileId, long listingId)
    {
        using var c = _db.Open();
        var item = c.Query(ListingSql + " AND pl.listing_id=$l", ReadListing, ("$p", profileId), ("$l", listingId)).FirstOrDefault();
        if (item is null) return null;
        // Rank depende do conjunto completo do perfil.
        var all = GetListings(profileId, "all", "rank");
        return all.FirstOrDefault(x => x.Id == listingId);
    }

    /// <summary>
    /// Anexa histórico de preço e a análise ATUAL. Uma análise feita sobre uma versão anterior do anúncio (dados novos depois dela: preço,
    /// local, descrição) NÃO é a análise atual: não aparece como nota do anúncio, não tem posição no ranking e não desloca a posição dos
    /// demais; o anúncio vem com <see cref="ListingDto.AnalysisOutdated"/> até ser reanalisado. O histórico continua em ListAnalyses.
    /// Vale para qualquer perfil que compartilhe o anúncio: a conferência é pela versão do anúncio, não pelo perfil que a atualizou.
    /// </summary>
    List<ListingDto> Decorate(SqliteConnection c, long profileId, List<ListingDto> items, string sort)
    {
        var latestAnalyses = c.Query(@"SELECT * FROM analyses a WHERE a.profile_id=$p AND a.id=(SELECT MAX(id) FROM analyses WHERE profile_id=a.profile_id AND listing_id=a.listing_id)",
            ReadAnalysis, ("$p", profileId)).ToDictionary(a => a.ListingId);
        var currentVersion = items.ToDictionary(i => i.Id, i => i.VersionId);
        var analyses = latestAnalyses.Where(kv => !currentVersion.TryGetValue(kv.Key, out var v) || kv.Value.VersionId >= v)
            .ToDictionary(kv => kv.Key, kv => kv.Value.Dto);
        var history = c.Query(@"SELECT h.listing_id, h.observed_at, h.price FROM price_history h
                                WHERE h.listing_id IN (SELECT listing_id FROM profile_listings WHERE profile_id=$p) ORDER BY h.id",
            r => (r.Lng("listing_id"), new PricePointDto(r.Date("observed_at")!.Value, r.Dec("price")!.Value)), ("$p", profileId))
            .GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.Select(x => x.Item2).ToList());

        // Posição no ranking calculada sobre TODOS os anúncios ativos do perfil com nota (exclui descartados).
        var ranked = c.Query(@"SELECT a.listing_id, a.score FROM analyses a
                               JOIN profile_listings pl ON pl.listing_id=a.listing_id AND pl.profile_id=a.profile_id
                               WHERE a.profile_id=$p AND pl.state <> 'discarded' AND pl.auto_hidden_reason IS NULL AND a.score IS NOT NULL
                                 AND a.id=(SELECT MAX(id) FROM analyses WHERE profile_id=a.profile_id AND listing_id=a.listing_id)
                                 AND a.listing_version_id >= (SELECT MAX(id) FROM listing_versions WHERE listing_id=a.listing_id)
                               ORDER BY a.score DESC, a.listing_id",
            r => r.Lng("listing_id"), ("$p", profileId));
        var rankOf = ranked.Select((id, idx) => (id, idx)).ToDictionary(x => x.id, x => x.idx + 1);

        var result = items.Select(i => i with
        {
            PriceHistory = history.GetValueOrDefault(i.Id) ?? [],
            Analysis = analyses.TryGetValue(i.Id, out var a) ? a with { Rank = rankOf.TryGetValue(i.Id, out var rk) ? rk : null } : null,
            AnalysisOutdated = latestAnalyses.ContainsKey(i.Id) && !analyses.ContainsKey(i.Id),
        }).ToList();

        IEnumerable<ListingDto> ordered = sort switch
        {
            "price" => result.OrderBy(x => x.Price is null).ThenBy(x => x.Price),
            "recent" => result.OrderByDescending(x => x.FirstSeenAt),
            _ => result.OrderBy(x => x.Analysis?.Rank is null).ThenBy(x => x.Analysis?.Rank).ThenByDescending(x => x.FirstSeenAt),
        };
        return ordered.ToList();
    }

    public bool SetState(long profileId, long listingId, string state)
    {
        if (state is not ("new" or "favorite" or "discarded" or "purchased")) throw new ArgumentException("Estado inválido.");
        using var c = _db.Open();
        return c.Tx(() =>
        {
            var old = c.Scalar("SELECT state FROM profile_listings WHERE profile_id=$p AND listing_id=$l", ("$p", profileId), ("$l", listingId)) as string;
            if (old is null) return false;
            // Só descartar/restaurar muda o conjunto de comparáveis dos outros anúncios do perfil.
            bool togglesComparable = (old == "discarded") != (state == "discarded");
            // A decisão do usuário vale mais que a classificação automática: qualquer mudança de estado limpa a ocultação.
            c.Exec("UPDATE profile_listings SET state=$s, auto_hidden_reason=NULL, state_changed_at=CASE WHEN $t=1 THEN $now ELSE state_changed_at END WHERE profile_id=$p AND listing_id=$l",
                ("$s", state), ("$t", togglesComparable ? 1 : 0), ("$now", Now()), ("$p", profileId), ("$l", listingId));
            return true;
        });
    }

    /// <summary>
    /// Oculta (reason != null) ou volta a mostrar (null) um resultado indexado que a Central classificou. Só mexe em anúncios no estado
    /// "new": favoritos, comprados e descartados pelo usuário nunca são alterados. Nada é apagado. Retorna true se mudou.
    /// </summary>
    public bool SetAutoHidden(long profileId, long listingId, string? reason)
    {
        using var c = _db.Open();
        return c.Exec("UPDATE profile_listings SET auto_hidden_reason=$r WHERE profile_id=$p AND listing_id=$l AND state='new' AND auto_hidden_reason IS NOT $r",
            ("$r", reason is null ? null : Text.Line(reason, 400)), ("$p", profileId), ("$l", listingId)) > 0;
    }

    /// <summary>O anúncio (fonte, id) já está associado a este perfil?</summary>
    public bool IsInProfile(long profileId, string source, string sourceId)
    {
        using var c = _db.Open();
        return c.Scalar("SELECT 1 FROM profile_listings pl JOIN listings l ON l.id=pl.listing_id WHERE pl.profile_id=$p AND l.source=$s AND l.source_id=$sid",
            ("$p", profileId), ("$s", source), ("$sid", sourceId)) is not null;
    }

    /// <summary>
    /// Vale gastar uma extração da página? Sim se o anúncio é desconhecido ou indexado sem dados da página (inclusive no formato antigo)
    /// ou se a última leitura é mais velha que <paramref name="maxAge"/>. Anúncio importado manualmente nunca é extraído.
    /// </summary>
    public bool NeedsExtraction(string source, string sourceId, TimeSpan maxAge)
    {
        using var c = _db.Open();
        var rows = c.Query(@"SELECT l.extracted_at, l.extract_attempted_at, l.extract_failures, v.description FROM listings l
                             JOIN listing_versions v ON v.id=(SELECT MAX(id) FROM listing_versions WHERE listing_id=l.id)
                             WHERE l.source=$s AND l.source_id=$sid",
            r => (At: r.Str("extracted_at"), Attempted: r.Str("extract_attempted_at"), Failures: r.Int("extract_failures"), Desc: r.Str("description")),
            ("$s", source), ("$sid", sourceId));
        if (rows.Count == 0) return true;
        var row = rows[0];
        if (!IndexedListing.IsIndexed(row.Desc)) return false;
        if (!BackoffAllows(row.Failures, row.Attempted)) return false; // indisponível/sem dado nas últimas tentativas: não reconsulta já
        if (!IndexedListing.HasPageData(row.Desc) || row.At is null) return true;
        return DateTimeOffset.UtcNow - ParseStamp(row.At) > maxAge;
    }

    static DateTimeOffset ParseStamp(string s) =>
        DateTimeOffset.Parse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);

    /// <summary>Tentativas seguidas sem dado (página indisponível ou sem o preço que já existia) após as quais a Central para de consultar o anúncio.</summary>
    public const int MaxExtractFailures = 4;

    /// <summary>Espera mínima depois da n-ésima tentativa sem dado: 24 h, 48 h, 96 h; na quarta, nunca mais automaticamente.</summary>
    public static TimeSpan ExtractBackoff(int failures) => TimeSpan.FromHours(24 * Math.Pow(2, Math.Max(0, failures - 1)));

    static bool BackoffAllows(int failures, string? attemptedAt)
    {
        if (failures <= 0) return true;
        if (failures >= MaxExtractFailures) return false;
        return attemptedAt is null || DateTimeOffset.UtcNow - ParseStamp(attemptedAt) >= ExtractBackoff(failures);
    }

    /// <summary>
    /// Registra uma tentativa de leitura da página que não trouxe dados (indisponível). Só anúncios indexados; importações manuais nunca
    /// são tocadas. Só contadores: título, preço, local, descrição, estado e análises não mudam.
    /// </summary>
    public void RecordExtractFailure(string source, string sourceId)
    {
        using var c = _db.Open();
        c.Tx(() =>
        {
            var row = c.Query(@"SELECT l.id, v.description FROM listings l
                                JOIN listing_versions v ON v.id=(SELECT MAX(id) FROM listing_versions WHERE listing_id=l.id)
                                WHERE l.source=$s AND l.source_id=$sid",
                r => (Id: r.Lng("id"), Desc: r.Str("description")), ("$s", source), ("$sid", sourceId)).FirstOrDefault();
            if (row == default || !IndexedListing.IsIndexed(row.Desc)) return 0;
            return c.Exec("UPDATE listings SET extract_attempted_at=$now, extract_failures=extract_failures+1 WHERE id=$l", ("$now", Now()), ("$l", row.Id));
        });
    }

    /// <summary>Anúncio indexado já salvo, sem dados da página, que vale tentar ler de novo (fora ou dentro do topo da busca atual).</summary>
    public sealed record BackfillCandidate(string Source, string SourceId, string Url, string Title);

    /// <summary>
    /// Anúncios indexados deste perfil e fonte que ainda não têm dados da página (inclusive no formato antigo), ativos (nem descartados
    /// nem ocultados) e cuja URL é de anúncio individual válido, respeitando o backoff de tentativas sem dado. Importações manuais nunca
    /// entram. Os nunca tentados vêm primeiro, depois os de tentativa mais antiga. No máximo <paramref name="limit"/>.
    /// </summary>
    public List<BackfillCandidate> BackfillCandidates(long profileId, string source, int limit, ISet<string>? exclude = null, Func<BackfillCandidate, bool>? accept = null)
    {
        if (limit <= 0) return [];
        using var c = _db.Open();
        var rows = c.Query(@"SELECT l.source_id, l.url, l.extract_attempted_at, l.extract_failures, v.title, v.description
                             FROM profile_listings pl
                             JOIN listings l ON l.id=pl.listing_id
                             JOIN listing_versions v ON v.id=(SELECT MAX(id) FROM listing_versions WHERE listing_id=l.id)
                             WHERE pl.profile_id=$p AND l.source=$s AND pl.state <> 'discarded' AND pl.auto_hidden_reason IS NULL
                             ORDER BY pl.first_seen_at DESC, l.id DESC",
            r => (SourceId: r.Str("source_id")!, Url: r.Str("url"), Attempted: r.Str("extract_attempted_at"), Failures: r.Int("extract_failures"),
                  Title: r.Str("title")!, Desc: r.Str("description")),
            ("$p", profileId), ("$s", source));
        return rows
            .Where(x => IndexedListing.IsIndexed(x.Desc) && !IndexedListing.HasPageData(x.Desc))
            .Where(x => exclude is null || !exclude.Contains(x.SourceId))
            .Where(x => BackoffAllows(x.Failures, x.Attempted))
            .Where(x => TavilyListingSearch.TryListingUrl(source, x.Url, out var uri) && SourceIds.FromUrl(source, uri.AbsoluteUri) == x.SourceId)
            .OrderBy(x => x.Attempted is null ? 0 : 1).ThenBy(x => x.Attempted, StringComparer.Ordinal)
            .Select(x => new BackfillCandidate(source, x.SourceId, x.Url!, x.Title))
            .Where(x => accept is null || accept(x))
            .Take(limit)
            .ToList();
    }

    sealed record StaleRow(long Id, string State, string? StateChangedAt, long VersionId, string CollectedAt, string Title, string? Description,
        decimal? Price, string? Url, long AnVersion, string? AnAt, ItemCondition Cond, string? Hidden = null);

    /// <summary>
    /// Anúncios ativos do perfil cuja análise mais recente está desatualizada: sem análise, versão do anúncio mais nova,
    /// perfil/configurações alterados depois da leitura dos dados da análise, ou comparável do MESMO perfil
    /// (mesmo modelo e condição, com preço e URL válidos) novo, alterado, descartado/restaurado depois dela.
    /// Um comparável que DEIXOU de ser comparável (perdeu o preço, título editado) também invalida: confere a versão
    /// que ele tinha quando a análise foi feita. Comparável descartado antes da análise não invalida.
    /// Só os anúncios alterados depois da análise mais antiga entram na comparação (evita O(n²) em perfis grandes).
    /// </summary>
    public List<long> ListingsNeedingAnalysis(long profileId)
    {
        using var c = _db.Open();
        var profileStamp = c.Scalar("SELECT updated_at FROM profiles WHERE id=$p", ("$p", profileId)) as string;
        if (profileStamp is null) return [];
        var settingsStamp = c.Scalar("SELECT value FROM settings WHERE key='analysis_stamp'") as string ?? "";
        var rows = c.Query(@"SELECT pl.listing_id, pl.state, pl.state_changed_at, pl.auto_hidden_reason, l.url, v.id AS version_id, v.collected_at, v.title, v.description, v.price,
                               (SELECT listing_version_id FROM analyses a WHERE a.profile_id=pl.profile_id AND a.listing_id=pl.listing_id ORDER BY a.id DESC LIMIT 1) AS an_version,
                               (SELECT COALESCE(inputs_at, created_at) FROM analyses a WHERE a.profile_id=pl.profile_id AND a.listing_id=pl.listing_id ORDER BY a.id DESC LIMIT 1) AS an_at
                             FROM profile_listings pl
                             JOIN listings l ON l.id=pl.listing_id
                             JOIN listing_versions v ON v.id=(SELECT MAX(id) FROM listing_versions WHERE listing_id=pl.listing_id)
                             WHERE pl.profile_id=$p ORDER BY pl.listing_id",
            r => new StaleRow(r.Lng("listing_id"), r.Str("state")!, r.Str("state_changed_at"), r.Lng("version_id"), r.Str("collected_at")!, r.Str("title")!,
                r.Str("description"), r.Dec("price"), r.Str("url"),
                r.IsDBNull(r.GetOrdinal("an_version")) ? 0L : r.Lng("an_version"), r.Str("an_at"), ItemCondition.Unknown, r.Str("auto_hidden_reason")), ("$p", profileId))
            .Select(x => x with { Cond = PriceParser.Condition(x.Title + " " + x.Description) }).ToList();
        // Datas ISO-8601 UTC com o mesmo formato (SqlExt.Iso): comparação de texto preserva a ordem cronológica.
        static bool After(string? a, string b) => a is not null && string.CompareOrdinal(a, b) > 0;

        var result = new List<long>();
        var upToDate = new List<StaleRow>();
        // Ocultados por irrelevância não gastam análise (IA/pesquisa); descartados também não.
        foreach (var x in rows.Where(x => x.State != "discarded" && x.Hidden is null))
        {
            bool stale = x.AnAt is null || x.AnVersion < x.VersionId || After(profileStamp, x.AnAt) || After(settingsStamp, x.AnAt);
            if (stale) result.Add(x.Id); else upToDate.Add(x);
        }
        if (upToDate.Count == 0) return result;

        // Pré-filtro: só interessa quem mudou depois da análise mais antiga ainda "em dia".
        var oldest = upToDate.Select(x => x.AnAt!).OrderBy(v => v, StringComparer.Ordinal).First();
        var changed = rows.Where(o => After(o.CollectedAt, oldest) || After(o.StateChangedAt, oldest)).ToList();
        if (changed.Count == 0) return result;
        var history = changed.ToDictionary(o => o.Id, o => c.Query(
            "SELECT collected_at, title, description, price FROM listing_versions WHERE listing_id=$l ORDER BY id",
            r => (At: r.Str("collected_at")!, Title: r.Str("title")!, Description: r.Str("description"), Price: r.Dec("price")), ("$l", o.Id)));

        bool Comparable(StaleRow x, StaleRow o, string title, string? description, decimal? price) =>
            price is > 0 && SafeUrl.TryHttp(o.Url, out _)
            && ReferenceMatching.Matches(x.Title, x.Cond, title, PriceParser.Condition(title + " " + description));

        foreach (var x in upToDate)
        {
            bool stale = changed.Any(o =>
            {
                if (o.Id == x.Id || o.Hidden is not null || !(After(o.CollectedAt, x.AnAt!) || After(o.StateChangedAt, x.AnAt!))) return false;
                if (o.State == "discarded" && !After(o.StateChangedAt, x.AnAt!)) return false; // descartado antes da análise
                if (Comparable(x, o, o.Title, o.Description, o.Price)) return true;
                // Versão que o comparável tinha quando a análise leu os dados: se casava, a análise usou um valor que mudou.
                var then = history[o.Id].LastOrDefault(v => string.CompareOrdinal(v.At, x.AnAt!) <= 0);
                return then != default && Comparable(x, o, then.Title, then.Description, then.Price);
            });
            if (stale) result.Add(x.Id);
        }
        result.Sort();
        return result;
    }

    /// <summary>
    /// Enfileira uma reanálise automática (kind "reanalysis") se o perfil não está pausado, o agendador está ligado e há anúncios
    /// desatualizados. Retorna true se enfileirou (ou já havia uma pendente). Ações explícitas (executar agora, importar) não passam por aqui.
    /// </summary>
    public bool QueueReanalysisIfNeeded(long profileId)
    {
        using (var c = _db.Open())
            if (c.Scalar("SELECT paused FROM profiles WHERE id=$p", ("$p", profileId)) is not long paused || paused == 1) return false;
        if (!GetSettings().SchedulerEnabled) return false;
        if (ListingsNeedingAnalysis(profileId).Count == 0) return false;
        EnqueueRun(profileId, "reanalysis");
        return true;
    }

    /// <summary>Configurações/segredos mudaram: todos os perfis ativos com análises desatualizadas ganham uma reanálise.</summary>
    public int QueueReanalysisForAll() => ListProfiles().Count(p => QueueReanalysisIfNeeded(p.Id));

    public (long VersionId, ListingDto Listing)? LatestVersion(long profileId, long listingId)
    {
        using var c = _db.Open();
        var row = c.Query(ListingSql + " AND pl.listing_id=$l", r => (r.Lng("version_id"), ReadListing(r)), ("$p", profileId), ("$l", listingId)).FirstOrDefault();
        return row == default ? null : row;
    }

    // ---------- análises ----------

    (long ListingId, AnalysisDto Dto, long VersionId) ReadAnalysis(SqliteDataReader r)
    {
        var dto = Json.De<AnalysisDto>(r.Str("result_json"))!;
        return (r.Lng("listing_id"), dto with { Id = r.Lng("id"), Version = r.Int("version"), CreatedAt = r.Date("created_at")!.Value }, r.Lng("listing_version_id"));
    }

    /// <param name="inputsAt">Instante em que os dados usados (perfil, comparáveis, configurações) foram lidos; padrão: agora.</param>
    /// <param name="facts">Fatos extraídos pela IA e a chave dos dados que os geraram; permitem reaproveitá-los em reanálises automáticas.</param>
    public long SaveAnalysis(long profileId, long listingId, long versionId, AnalysisDto a, DateTimeOffset? inputsAt = null,
        (string Key, AiFacts Facts)? facts = null)
    {
        using var c = _db.Open();
        return c.Tx(() =>
        {
            int version = Convert.ToInt32(c.Scalar("SELECT COALESCE(MAX(version),0)+1 FROM analyses WHERE profile_id=$p AND listing_id=$l", ("$p", profileId), ("$l", listingId)));
            var now = Now();
            c.Exec(@"INSERT INTO analyses(profile_id,listing_id,listing_version_id,version,created_at,inputs_at,provider,model,score,confidence,result_json,facts_key,facts_json)
                     VALUES($p,$l,$v,$ver,$now,$in,$prov,$m,$s,$conf,$json,$fk,$fj)",
                ("$p", profileId), ("$l", listingId), ("$v", versionId), ("$ver", version), ("$now", now), ("$in", inputsAt is { } t ? SqlExt.Iso(t) : now),
                ("$prov", a.Provider), ("$m", a.Model), ("$s", a.Score), ("$conf", a.Confidence), ("$json", Json.Ser(a)),
                ("$fk", facts?.Key), ("$fj", facts is { } f ? Json.Ser(f.Facts) : null));
            return Convert.ToInt64(c.Scalar("SELECT last_insert_rowid()"));
        });
    }

    /// <summary>Fatos da IA da análise MAIS RECENTE do anúncio (null se ela não os tem: IA desligada ou falhou).</summary>
    public (string Key, AiFacts Facts)? LatestFacts(long profileId, long listingId)
    {
        using var c = _db.Open();
        var row = c.Query("SELECT facts_key, facts_json FROM analyses WHERE profile_id=$p AND listing_id=$l ORDER BY id DESC LIMIT 1",
            r => (Key: r.Str("facts_key"), Json: r.Str("facts_json")), ("$p", profileId), ("$l", listingId)).FirstOrDefault();
        if (row.Key is null || row.Json is null) return null;
        try { return Json.De<AiFacts>(row.Json) is { } f ? (row.Key, f) : null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public List<AnalysisDto> ListAnalyses(long profileId, long listingId)
    {
        using var c = _db.Open();
        return c.Query("SELECT * FROM analyses WHERE profile_id=$p AND listing_id=$l ORDER BY id DESC", r => ReadAnalysis(r).Dto, ("$p", profileId), ("$l", listingId));
    }

    // ---------- configurações e segredos ----------

    public SettingsDto GetSettings()
    {
        using var c = _db.Open();
        var s = Json.De<SettingsDto>(c.Scalar("SELECT value FROM settings WHERE key='settings'") as string) ?? new SettingsDto();
        var names = c.Query("SELECT name FROM secrets", r => r.Str("name")!);
        return s with { Secrets = new() { ["openai"] = names.Contains("openai"), ["anthropic"] = names.Contains("anthropic"), ["search"] = names.Contains("search") } };
    }

    /// <summary>Configurações que alteram o resultado das análises (IA, deslocamento, pesquisa) ou chaves mudaram: invalida análises.</summary>
    static void StampAnalysisInputs(SqliteConnection c) =>
        c.Exec("INSERT INTO settings(key,value) VALUES('analysis_stamp',$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$v", Now()));

    /// <summary>Muda quando o provedor de pesquisa ou a chave de pesquisa mudam: o cache de buscas em memória deve ser descartado.</summary>
    public string SearchStamp()
    {
        using var c = _db.Open();
        return c.Scalar("SELECT value FROM settings WHERE key='search_stamp'") as string ?? "";
    }

    static void StampSearch(SqliteConnection c) =>
        c.Exec("INSERT INTO settings(key,value) VALUES('search_stamp',$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$v", Now() + "/" + Guid.NewGuid().ToString("N")));

    public void SaveSettings(SettingsDto s)
    {
        s = s with { Travel = s.Travel with { Origin = s.Travel.Origin is null ? null : s.Travel.Origin with { Label = Text.Line(s.Travel.Origin.Label, 200) } } };
        using var c = _db.Open();
        var old = Json.De<SettingsDto>(c.Scalar("SELECT value FROM settings WHERE key='settings'") as string) ?? new SettingsDto();
        string Relevant(SettingsDto x) => Json.Ser(new { x.Ai, x.Travel, x.Search }); // tupla não serializaria (campos): usar tipo anônimo
        c.Exec("INSERT INTO settings(key,value) VALUES('settings',$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$v", Json.Ser(s with { Secrets = new() })));
        if (Relevant(old) != Relevant(s)) StampAnalysisInputs(c);
        if (Json.Ser(old.Search) != Json.Ser(s.Search)) StampSearch(c);
    }

    public void PutSecret(string name, byte[]? blob)
    {
        using var c = _db.Open();
        if (blob is null) c.Exec("DELETE FROM secrets WHERE name=$n", ("$n", name));
        else c.Exec("INSERT INTO secrets(name,blob) VALUES($n,$b) ON CONFLICT(name) DO UPDATE SET blob=$b", ("$n", name), ("$b", blob));
        StampAnalysisInputs(c);
        if (name == "search") StampSearch(c);
    }

    public byte[]? GetSecretBlob(string name)
    {
        using var c = _db.Open();
        return c.Scalar("SELECT blob FROM secrets WHERE name=$n", ("$n", name)) as byte[];
    }
}
