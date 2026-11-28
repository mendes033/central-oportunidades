import { useEffect, useMemo, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { toApiError } from '../api';
import { Icon } from '../components/Icon';
import { useToast } from '../components/Toast';
import { Badge, Button, EmptyState, ErrorState, Field, LinkButton, Notice, Section, Skeleton, Toggle, describedBy, numOrNull } from '../components/ui';
import { formatFrequency, splitLines, splitList } from '../format';
import { FREQUENCY_PRESETS, hasErrors, makeProfile, toProfileInput, toggleSource, validateProfile } from '../forms';
import type { FieldErrors } from '../forms';
import { hrefs, navigate, useApi, useAsync, useProfiles } from '../hooks';
import type { Condition, GeocodeResult, Origin, ProfileInput, ProfileProvider } from '../types';

const FALLBACK_SOURCES = ['manual', 'olx', 'facebook-marketplace'];
const FEASIBILITY: Record<string, { label: string; tone: 'ok' | 'warn' | 'bad' }> = {
  viable: { label: 'Disponível', tone: 'ok' },
  limited: { label: 'Busca por link + importação', tone: 'warn' },
  unavailable: { label: 'Indisponível', tone: 'bad' },
};

/** Cidade de origem: busca por nome, escolha explícita entre resultados ambíguos. */
export function OriginPicker({
  idPrefix,
  value,
  onChange,
  inheritLabel,
}: {
  idPrefix: string;
  value: Origin | null;
  onChange: (o: Origin | null) => void;
  inheritLabel?: string;
}) {
  const { api } = useApi();
  const [query, setQuery] = useState('');
  const [state, setState] = useState<{ status: 'idle' | 'loading' | 'done' | 'error'; results: GeocodeResult[]; message?: string }>({ status: 'idle', results: [] });

  async function search() {
    if (!query.trim()) return;
    setState({ status: 'loading', results: [] });
    try {
      const r = await api.geocode(query.trim());
      const uniq = r.results.filter((p, i, all) => all.findIndex((o) => o.label === p.label) === i);
      setState({ status: 'done', results: uniq, message: uniq.length ? undefined : 'Nenhuma localidade encontrada. Tente "Cidade, UF".' });
    } catch (e) {
      setState({ status: 'error', results: [], message: toApiError(e).message });
    }
  }

  return (
    <div className="origin">
      <p className="origin__current" aria-live="polite">
        <Icon name="search" size={16} />
        <span>
          {value ? (
            <>
              Origem: <strong>{value.label}</strong>
            </>
          ) : (
            inheritLabel ?? 'Origem não definida'
          )}
        </span>
        {value && inheritLabel ? (
          <button type="button" className="linkbtn" onClick={() => onChange(null)}>
            Usar a das configurações
          </button>
        ) : null}
      </p>
      <div className="inline-field">
        <input
          id={`${idPrefix}-q`}
          type="text"
          aria-label="Buscar cidade de origem"
          placeholder="Ex.: Campinas, SP"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') {
              e.preventDefault();
              void search();
            }
          }}
        />
        <Button icon="search" busy={state.status === 'loading'} disabled={!query.trim()} onClick={() => void search()}>
          Localizar
        </Button>
      </div>
      {state.status === 'error' ? (
        <Notice tone="bad" role="alert">
          {state.message}
        </Notice>
      ) : null}
      {state.status === 'done' && state.message ? <p className="muted small">{state.message}</p> : null}
      {state.results.length > 0 ? (
        <ul className="picklist" aria-label="Escolha a localidade correta">
          {state.results.map((r) => (
            <li key={`${r.lat}:${r.lon}`}>
              <button
                type="button"
                onClick={() => {
                  onChange({ label: r.label, lat: r.lat, lon: r.lon });
                  setState({ status: 'idle', results: [] });
                  setQuery('');
                }}
              >
                <Icon name="check" size={16} />
                <span>{r.label}</span>
              </button>
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

export function ProfileFormPage({ id }: { id: number | null }) {
  const { api } = useApi();
  const { push } = useToast();
  const { refresh } = useProfiles();
  const editing = id !== null;

  const loaded = useAsync(() => api.getProfile(id ?? 0), [api, id], editing);
  const sources = useAsync(() => api.listSources(), [api]);
  const providers = useAsync(() => api.listProviders(), [api]);
  const settings = useAsync(() => api.getSettings(), [api]);

  const [draft, setDraft] = useState<ProfileInput>(() => makeProfile('', '', '', null, 360));
  const [kw, setKw] = useState('');
  const [must, setMust] = useState('');
  const [nice, setNice] = useState('');
  const [ready, setReady] = useState(!editing);
  const [dirty, setDirty] = useState(false);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [models, setModels] = useState<{ status: 'idle' | 'loading' | 'done' | 'error'; list: string[]; message?: string }>({ status: 'idle', list: [] });
  const formRef = useRef<HTMLFormElement>(null);

  useEffect(() => {
    if (!editing || !loaded.data) return;
    const input = toProfileInput(loaded.data);
    setDraft(input);
    setKw(input.params.keywords.join(', '));
    setMust(input.params.mustHave.join('\n'));
    setNice(input.params.niceToHave.join('\n'));
    setReady(true);
    setDirty(false);
  }, [editing, loaded.data]);

  useEffect(() => {
    if (!dirty) return;
    const h = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener('beforeunload', h);
    return () => window.removeEventListener('beforeunload', h);
  }, [dirty]);

  function patch(fn: (d: ProfileInput) => ProfileInput) {
    setDraft(fn);
    setDirty(true);
  }
  const setParams = (p: Partial<ProfileInput['params']>) => patch((d) => ({ ...d, params: { ...d.params, ...p } }));

  const sourceList = sources.data ?? [];
  const sourceOrder = sourceList.length ? sourceList.map((s) => s.id) : FALLBACK_SOURCES;
  const providerInfo = providers.data?.find((p) => p.id === draft.ai.provider);
  const settingsOrigin = settings.data?.travel.origin ?? null;

  const full = useMemo<ProfileInput>(
    () => ({ ...draft, params: { ...draft.params, keywords: splitList(kw), mustHave: splitLines(must), niceToHave: splitLines(nice) } }),
    [draft, kw, must, nice],
  );

  async function loadModels() {
    if (draft.ai.provider === 'inherit') return;
    setModels({ status: 'loading', list: [] });
    try {
      const r = await api.listModels(draft.ai.provider);
      setModels({ status: 'done', list: r.models, message: r.models.length ? undefined : 'O provedor não devolveu uma lista. Digite o identificador do modelo.' });
    } catch (e) {
      setModels({ status: 'error', list: [], message: toApiError(e).message });
    }
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    setSaveError(null);
    const errs = validateProfile(full);
    setErrors(errs);
    if (hasErrors(errs)) {
      const first = Object.keys(errs)[0]!;
      const el = formRef.current?.querySelector<HTMLElement>(`[data-field="${first}"] input, [data-field="${first}"] textarea, [data-field="${first}"] select, [data-field="${first}"]`);
      el?.scrollIntoView({ block: 'center', behavior: 'smooth' });
      el?.focus({ preventScroll: true });
      return;
    }
    setSaving(true);
    try {
      const result = editing ? await api.updateProfile(id!, full) : await api.createProfile(full);
      setDirty(false);
      await refresh();
      push(editing ? 'Perfil atualizado. Os anúncios serão reavaliados na próxima execução.' : `Perfil "${result.name}" criado.`);
      navigate(hrefs.profile(result.id));
    } catch (err) {
      setSaveError(toApiError(err).message);
    } finally {
      setSaving(false);
    }
  }

  const title = editing ? 'Editar perfil' : 'Novo perfil';

  if (editing && !ready) {
    return (
      <div className="page">
        {loaded.error ? (
          <ErrorState error={loaded.error} onRetry={loaded.reload} title="Não foi possível carregar o perfil" />
        ) : (
          <div role="status" aria-busy="true" className="stack">
            <span className="sr-only">Carregando perfil…</span>
            <Skeleton w="40%" h={36} />
            <Skeleton h={220} r={24} />
            <Skeleton h={220} r={24} />
          </div>
        )}
      </div>
    );
  }
  if (editing && loaded.error && loaded.error.status === 404) {
    return (
      <div className="page">
        <EmptyState icon="question" title="Perfil não encontrado" action={<LinkButton href={hrefs.overview()} icon="back">Voltar à visão geral</LinkButton>}>
          Ele pode ter sido excluído.
        </EmptyState>
      </div>
    );
  }

  const inheritLabel = settingsOrigin ? `Usando a origem das configurações: ${settingsOrigin.label}` : 'Sem origem: o custo de deslocamento ficará desconhecido. Defina aqui ou em Configurações.';

  return (
    <div className="page page--form">
      <header className="page__head">
        <div>
          <a className="backlink" href={editing ? hrefs.profile(id!) : hrefs.overview()}>
            <Icon name="back" size={16} /> {editing ? 'Voltar ao perfil' : 'Visão geral'}
          </a>
          <h1>{title}</h1>
          <p className="muted prose">Descreva em linguagem natural o que você procura. A IA usa esse texto, os requisitos e o orçamento para avaliar cada anúncio.</p>
        </div>
      </header>

      <form ref={formRef} className="formgrid" onSubmit={(e) => void submit(e)} noValidate>
        <Section title="O que você procura" icon="search">
          <div className="fields fields--2">
            <Field id="pf-name" label="Nome do perfil" error={errors.name} className="span-2">
              <span data-field="name" className="contents">
                <input id="pf-name" type="text" maxLength={140} value={draft.name} aria-invalid={!!errors.name} aria-describedby={describedBy('pf-name', null, errors.name)} onChange={(e) => patch((d) => ({ ...d, name: e.target.value }))} placeholder="Ex.: Notebook para edição de vídeo" />
              </span>
            </Field>
            <Field id="pf-desc" label="Descrição" hint="Texto livre: uso pretendido, preferências, o que é inegociável." error={errors.description} className="span-2">
              <span data-field="description" className="contents">
                <textarea id="pf-desc" rows={4} value={draft.description} aria-invalid={!!errors.description} aria-describedby={describedBy('pf-desc', 'h', errors.description)} onChange={(e) => patch((d) => ({ ...d, description: e.target.value }))} />
              </span>
            </Field>
            <Field id="pf-kw" label="Palavras-chave" hint="Separe por vírgula. Usadas para pesquisar anúncios, links de busca e referências.">
              <input id="pf-kw" type="text" value={kw} aria-describedby="pf-kw-hint" onChange={(e) => { setKw(e.target.value); setDirty(true); }} placeholder="notebook, i7, 16gb" />
            </Field>
            <Field id="pf-cond" label="Condição">
              <select id="pf-cond" value={draft.params.condition} onChange={(e) => setParams({ condition: e.target.value as Condition })}>
                <option value="any">Novo ou usado</option>
                <option value="new">Somente novo</option>
                <option value="used">Somente usado</option>
              </select>
            </Field>
            <Field id="pf-must" label="Requisitos obrigatórios" hint="Um por linha. Não atendido reduz a nota, mas não elimina o anúncio.">
              <textarea id="pf-must" rows={4} value={must} aria-describedby="pf-must-hint" onChange={(e) => { setMust(e.target.value); setDirty(true); }} placeholder={'16 GB de RAM\nSSD'} />
            </Field>
            <Field id="pf-nice" label="Desejáveis" hint="Um por linha.">
              <textarea id="pf-nice" rows={4} value={nice} aria-describedby="pf-nice-hint" onChange={(e) => { setNice(e.target.value); setDirty(true); }} placeholder={'Placa de vídeo dedicada\nTela IPS'} />
            </Field>
            {errors.params ? <p className="field__error span-2">{errors.params}</p> : null}
          </div>
        </Section>

        <Section title="Orçamento e deslocamento" icon="bag" hint="O orçamento vale para o custo total: anúncio, melhorias e deslocamento.">
          <div className="fields fields--2">
            <Field id="pf-budget" label="Orçamento total (R$)" error={errors.budgetTotal} className="span-2">
              <span data-field="budgetTotal" className="contents">
                <input id="pf-budget" type="number" inputMode="decimal" min={0} step="any" value={draft.budgetTotal ?? ''} aria-invalid={!!errors.budgetTotal} aria-describedby={describedBy('pf-budget', null, errors.budgetTotal)} onChange={(e) => patch((d) => ({ ...d, budgetTotal: numOrNull(e.target.value) }))} placeholder="Sem limite" />
              </span>
            </Field>
            <Field id="pf-min" label="Preço mínimo do anúncio (R$)" error={errors.minPrice}>
              <span data-field="minPrice" className="contents">
                <input id="pf-min" type="number" inputMode="decimal" min={0} step="any" value={draft.params.minPrice ?? ''} aria-invalid={!!errors.minPrice} aria-describedby={describedBy('pf-min', null, errors.minPrice)} onChange={(e) => setParams({ minPrice: numOrNull(e.target.value) })} />
              </span>
            </Field>
            <Field id="pf-max" label="Preço máximo do anúncio (R$)" error={errors.maxPrice}>
              <span data-field="maxPrice" className="contents">
                <input id="pf-max" type="number" inputMode="decimal" min={0} step="any" value={draft.params.maxPrice ?? ''} aria-invalid={!!errors.maxPrice} aria-describedby={describedBy('pf-max', null, errors.maxPrice)} onChange={(e) => setParams({ maxPrice: numOrNull(e.target.value) })} />
              </span>
            </Field>
            <Field id="pf-loc" label="Região de busca">
              <input id="pf-loc" type="text" value={draft.params.location ?? ''} onChange={(e) => setParams({ location: e.target.value || null })} placeholder="Cidade, UF" />
            </Field>
            <Field id="pf-radius" label="Raio (km)" error={errors.radiusKm}>
              <span data-field="radiusKm" className="contents">
                <input id="pf-radius" type="number" inputMode="numeric" min={0} value={draft.params.radiusKm ?? ''} aria-invalid={!!errors.radiusKm} aria-describedby={describedBy('pf-radius', null, errors.radiusKm)} onChange={(e) => setParams({ radiusKm: numOrNull(e.target.value) })} />
              </span>
            </Field>
            <p className="muted small span-2">A pesquisa de anúncios indexados pode não trazer todos os preços ou localizações. Confira os filtros e a disponibilidade no anúncio original.</p>
            <div className="span-2 stack-sm">
              <strong className="fieldlabel">Origem do deslocamento</strong>
              <OriginPicker idPrefix="pf-origin" value={draft.origin} onChange={(o) => patch((d) => ({ ...d, origin: o }))} inheritLabel={inheritLabel} />
            </div>
          </div>
        </Section>

        <Section title="Fontes e frequência" icon="clock">
          <fieldset className="checklist" data-field="sources">
            <legend>Fontes</legend>
            {sources.loading && !sources.data ? <Skeleton h={64} r={14} /> : null}
            {sources.error ? (
              <Notice tone="warn" role="alert">
                Não foi possível carregar o catálogo de fontes ({sources.error.message}). Usando a lista básica.
              </Notice>
            ) : null}
            {(sourceList.length ? sourceList : FALLBACK_SOURCES.map((s) => ({ id: s, label: s, feasibility: 'limited' as const, mode: '', note: '', searchUrlTemplate: null }))).map((s) => {
              const f = FEASIBILITY[s.feasibility] ?? FEASIBILITY.limited!;
              const on = draft.sources.includes(s.id);
              return (
                <label key={s.id} className={on ? 'check is-on' : 'check'}>
                  <input type="checkbox" checked={on} onChange={(e) => patch((d) => ({ ...d, sources: toggleSource(d.sources, s.id, e.target.checked, sourceOrder) }))} />
                  <span className="check__body">
                    <span className="row wrap">
                      <strong>{s.label}</strong>
                      <Badge tone={f.tone}>{f.label}</Badge>
                    </span>
                    {s.mode ? <small className="muted">{s.mode}</small> : null}
                  </span>
                </label>
              );
            })}
            {errors.sources ? <p className="field__error">{errors.sources}</p> : null}
          </fieldset>

          <div className="stack-sm">
            <Field id="pf-freq" label="Frequência da execução (minutos)" hint={Number.isFinite(draft.frequencyMinutes) && !errors.frequencyMinutes ? formatFrequency(draft.frequencyMinutes) : undefined} error={errors.frequencyMinutes}>
              <span data-field="frequencyMinutes" className="contents">
                <input id="pf-freq" type="number" inputMode="numeric" min={15} max={43200} value={Number.isFinite(draft.frequencyMinutes) ? draft.frequencyMinutes : ''} aria-invalid={!!errors.frequencyMinutes} aria-describedby={describedBy('pf-freq', 'h', errors.frequencyMinutes)} onChange={(e) => patch((d) => ({ ...d, frequencyMinutes: e.target.value === '' ? Number.NaN : Number(e.target.value) }))} />
              </span>
            </Field>
            <div className="chips" role="group" aria-label="Atalhos de frequência">
              {FREQUENCY_PRESETS.map((p) => (
                <button key={p.minutes} type="button" className="chip" aria-pressed={draft.frequencyMinutes === p.minutes} onClick={() => patch((d) => ({ ...d, frequencyMinutes: p.minutes }))}>
                  {p.label}
                </button>
              ))}
            </div>
          </div>
          <Toggle id="pf-paused" checked={draft.paused} onChange={(v) => patch((d) => ({ ...d, paused: v }))} label="Pausar este perfil" hint="Pausado, ele não roda sozinho; você ainda pode importar e executar manualmente." />
        </Section>

        <Section title="Inteligência artificial" icon="sliders" hint="Cada perfil pode usar um modelo diferente do padrão das configurações.">
          <div className="fields">
            <Field id="pf-ai" label="Provedor">
              <select id="pf-ai" value={draft.ai.provider} onChange={(e) => { patch((d) => ({ ...d, ai: { provider: e.target.value as ProfileProvider, model: e.target.value === 'inherit' ? null : d.ai.model } })); setModels({ status: 'idle', list: [] }); }}>
                <option value="inherit">Usar o padrão das configurações</option>
                {(providers.data ?? []).map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.label}
                    {p.available ? '' : ' (indisponível)'}
                  </option>
                ))}
              </select>
            </Field>
            {draft.ai.provider === 'inherit' ? (
              <p className="muted small">
                Padrão atual: <strong>{settings.data ? (settings.data.ai.provider === 'none' ? 'nenhum (só regras determinísticas)' : settings.data.ai.provider + (settings.data.ai.model ? ` / ${settings.data.ai.model}` : '')) : '…'}</strong>
              </p>
            ) : (
              <>
                {providerInfo ? (
                  <Notice tone={providerInfo.available ? 'info' : 'warn'} title={providerInfo.available ? providerInfo.detail : `Indisponível: ${providerInfo.detail}`}>
                    {providerInfo.cost}
                  </Notice>
                ) : null}
                <Field id="pf-model" label="Modelo" hint="Opcional. Vazio usa o modelo padrão do provedor." error={errors.model}>
                  <span data-field="model" className="contents">
                    <input id="pf-model" type="text" list="pf-models" value={draft.ai.model ?? ''} aria-invalid={!!errors.model} aria-describedby={describedBy('pf-model', 'h', errors.model)} onChange={(e) => patch((d) => ({ ...d, ai: { ...d.ai, model: e.target.value || null } }))} />
                  </span>
                </Field>
                <datalist id="pf-models">
                  {[...(providerInfo?.models ?? []), ...models.list].map((m) => (
                    <option key={m} value={m} />
                  ))}
                </datalist>
                <div className="row wrap">
                  <Button icon="refresh" busy={models.status === 'loading'} onClick={() => void loadModels()}>
                    Consultar modelos
                  </Button>
                  {models.status === 'done' && !models.message ? <span className="muted small">{models.list.length} modelos carregados</span> : null}
                </div>
                {models.message ? (
                  <Notice tone={models.status === 'error' ? 'bad' : 'info'} role={models.status === 'error' ? 'alert' : 'status'}>
                    {models.message}
                  </Notice>
                ) : null}
              </>
            )}
          </div>
        </Section>

        <div className="formbar glass" role="group" aria-label="Salvar">
          <div className="formbar__msg">
            {saveError ? (
              <span className="formbar__err" role="alert">
                <Icon name="alert" size={16} /> {saveError}
              </span>
            ) : hasErrors(errors) ? (
              <span className="formbar__err" role="alert">
                <Icon name="alert" size={16} /> Corrija {Object.keys(errors).length} {Object.keys(errors).length === 1 ? 'campo' : 'campos'} para salvar.
              </span>
            ) : dirty ? (
              <span className="muted small">Alterações não salvas</span>
            ) : (
              <span className="muted small">{editing ? 'Sem alterações' : 'Preencha o nome para começar'}</span>
            )}
          </div>
          <LinkButton href={editing ? hrefs.profile(id!) : hrefs.overview()} variant="ghost">
            Cancelar
          </LinkButton>
          <Button type="submit" variant="primary" icon="check" busy={saving}>
            {saving ? 'Salvando…' : editing ? 'Salvar alterações' : 'Criar perfil'}
          </Button>
        </div>
      </form>
    </div>
  );
}
