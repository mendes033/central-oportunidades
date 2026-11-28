import { useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { toApiError } from '../api';
import { Icon } from '../components/Icon';
import { useToast } from '../components/Toast';
import { Badge, Button, ErrorState, Field, Notice, Section, Skeleton, Toggle, numOrNull } from '../components/ui';
import { useApi, useAsync } from '../hooks';
import type { SecretName, Settings, SettingsInput, SettingsProvider } from '../types';
import { OriginPicker } from './ProfileFormPage';

const SECRETS: Array<{ name: SecretName; label: string; hint: string }> = [
  { name: 'openai', label: 'API OpenAI', hint: 'Usada quando o provedor de IA é "API OpenAI".' },
  { name: 'anthropic', label: 'API Anthropic', hint: 'Usada quando o provedor de IA é "API Anthropic".' },
  { name: 'search', label: 'Pesquisa na web (Tavily)', hint: 'Necessária para pesquisar anúncios públicos indexados e preços de referência.' },
];

function toInput(s: Settings): SettingsInput {
  const { secrets, ...rest } = s;
  void secrets;
  return rest;
}

function SecretRow({ name, label, hint, configured, onChanged }: { name: SecretName; label: string; hint: string; configured: boolean; onChanged: (secrets: Settings['secrets']) => void }) {
  const { api } = useApi();
  const { push } = useToast();
  const [value, setValue] = useState('');
  const [busy, setBusy] = useState<'save' | 'remove' | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function save(next: string | null) {
    setBusy(next === null ? 'remove' : 'save');
    setError(null);
    try {
      const r = await api.putSecret(name, next);
      onChanged(r.secrets);
      setValue('');
      push(next === null ? `Chave de "${label}" removida.` : `Chave de "${label}" guardada com proteção do Windows.`, { tone: next === null ? 'info' : 'ok' });
    } catch (e) {
      setError(toApiError(e).message);
    } finally {
      setBusy(null);
    }
  }

  return (
    <li className="secret">
      <div className="secret__head">
        <strong>{label}</strong>
        <Badge tone={configured ? 'ok' : 'neutral'} icon={configured ? 'check' : 'dot'}>
          {configured ? 'Configurada' : 'Não configurada'}
        </Badge>
      </div>
      <p className="small muted">{hint}</p>
      <div className="inline-field">
        <input
          type="password"
          autoComplete="off"
          spellCheck={false}
          aria-label={`Nova chave: ${label}`}
          placeholder={configured ? 'Digite para substituir (o valor atual nunca é exibido)' : 'Cole a chave aqui'}
          value={value}
          onChange={(e) => setValue(e.target.value)}
        />
        <Button variant="primary" busy={busy === 'save'} disabled={!value.trim() || busy !== null} onClick={() => void save(value.trim())}>
          Guardar
        </Button>
        {configured ? (
          <Button variant="ghost" icon="trash" busy={busy === 'remove'} disabled={busy !== null} onClick={() => void save(null)}>
            Remover
          </Button>
        ) : null}
      </div>
      {error ? (
        <p className="field__error" role="alert">
          {error}
        </p>
      ) : null}
    </li>
  );
}

export function SettingsPage() {
  const { api } = useApi();
  const { push } = useToast();
  const loaded = useAsync(() => api.getSettings(), [api]);
  const providers = useAsync(() => api.listProviders(), [api]);

  const [draft, setDraft] = useState<SettingsInput | null>(null);
  const [secrets, setSecrets] = useState<Settings['secrets'] | null>(null);
  const [base, setBase] = useState<string>('');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [models, setModels] = useState<{ status: 'idle' | 'loading' | 'done' | 'error'; list: string[]; message?: string }>({ status: 'idle', list: [] });
  const [backup, setBackup] = useState<{ status: 'idle' | 'busy' | 'ok' | 'error'; text?: string }>({ status: 'idle' });

  useEffect(() => {
    if (!loaded.data) return;
    const input = toInput(loaded.data);
    setDraft(input);
    setSecrets(loaded.data.secrets);
    setBase(JSON.stringify(input));
  }, [loaded.data]);

  const dirty = draft !== null && JSON.stringify(draft) !== base;

  useEffect(() => {
    if (!dirty) return;
    const h = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener('beforeunload', h);
    return () => window.removeEventListener('beforeunload', h);
  }, [dirty]);

  if (!draft || !secrets) {
    return (
      <div className="page">
        <header className="page__head">
          <div>
            <p className="eyebrow">Central de Oportunidades</p>
            <h1>Configurações</h1>
          </div>
        </header>
        {loaded.error ? (
          <ErrorState error={loaded.error} onRetry={loaded.reload} title="Não foi possível carregar as configurações" />
        ) : (
          <div role="status" aria-busy="true" className="formgrid">
            <span className="sr-only">Carregando configurações…</span>
            <Skeleton h={240} r={24} />
            <Skeleton h={240} r={24} />
          </div>
        )}
      </div>
    );
  }

  const patch = (fn: (d: SettingsInput) => SettingsInput) => setDraft((d) => (d ? fn(d) : d));
  const providerInfo = providers.data?.find((p) => p.id === draft.ai.provider);
  const travelInvalid = !(draft.travel.consumptionKmPerL > 0) || draft.travel.fuelPricePerL < 0 || !Number.isFinite(draft.travel.fuelPricePerL);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (!draft || travelInvalid) return;
    setSaving(true);
    setError(null);
    try {
      const s = await api.putSettings(draft);
      const input = toInput(s);
      setDraft(input);
      setBase(JSON.stringify(input));
      setSecrets(s.secrets);
      push('Configurações salvas.');
    } catch (err) {
      setError(toApiError(err).message);
    } finally {
      setSaving(false);
    }
  }

  async function loadModels() {
    if (!draft || draft.ai.provider === 'none') return;
    setModels({ status: 'loading', list: [] });
    try {
      const r = await api.listModels(draft.ai.provider);
      setModels({ status: 'done', list: r.models, message: r.models.length ? undefined : 'O provedor não devolveu uma lista. Digite o identificador do modelo.' });
    } catch (err) {
      setModels({ status: 'error', list: [], message: toApiError(err).message });
    }
  }

  async function doBackup() {
    setBackup({ status: 'busy' });
    try {
      const r = await api.backup();
      setBackup({ status: 'ok', text: r.path });
    } catch (err) {
      setBackup({ status: 'error', text: toApiError(err).message });
    }
  }

  return (
    <div className="page page--form">
      <header className="page__head">
        <div>
          <p className="eyebrow">Central de Oportunidades</p>
          <h1>Configurações</h1>
          <p className="muted prose">Padrões usados por todos os perfis. Cada perfil pode sobrescrever o modelo de IA e a origem do deslocamento.</p>
        </div>
      </header>

      <form className="formgrid" onSubmit={(e) => void save(e)}>
        <Section title="Inteligência artificial" icon="sliders" hint="Sem provedor, a Central só aplica as regras de custo e ranking; requisitos ficam como desconhecidos.">
          <fieldset className="radiocards">
            <legend>Provedor padrão</legend>
            {(
              [
                { id: 'none', label: 'Nenhum (somente regras)', available: true, detail: 'Sem custo. Não avalia requisitos nem melhorias.' },
                ...(providers.data ?? []),
              ] as Array<{ id: SettingsProvider; label: string; available: boolean; detail: string; cost?: string }>
            ).map((p) => (
              <label key={p.id} className={draft.ai.provider === p.id ? 'radiocard is-on' : 'radiocard'}>
                <input type="radio" name="ai-provider" value={p.id} checked={draft.ai.provider === p.id} onChange={() => { patch((d) => ({ ...d, ai: { provider: p.id, model: p.id === d.ai.provider ? d.ai.model : null } })); setModels({ status: 'idle', list: [] }); }} />
                <span className="radiocard__body">
                  <span className="row wrap">
                    <strong>{p.label}</strong>
                    {p.id !== 'none' ? <Badge tone={p.available ? 'ok' : 'warn'}>{p.available ? 'Disponível' : 'Indisponível'}</Badge> : null}
                  </span>
                  <small className="muted">{p.detail}</small>
                </span>
              </label>
            ))}
            {providers.loading && !providers.data ? <Skeleton h={48} r={14} /> : null}
            {providers.error ? (
              <Notice tone="warn" role="alert">
                Não foi possível consultar os provedores: {providers.error.message}
              </Notice>
            ) : null}
          </fieldset>
          {providerInfo ? <p className="small muted">{providerInfo.cost}</p> : null}
          {draft.ai.provider !== 'none' ? (
            <div className="stack-sm">
              <Field id="st-model" label="Modelo" hint="Opcional. Vazio usa o padrão do provedor.">
                <input id="st-model" type="text" list="st-models" value={draft.ai.model ?? ''} aria-describedby="st-model-hint" onChange={(e) => patch((d) => ({ ...d, ai: { ...d.ai, model: e.target.value || null } }))} />
              </Field>
              <datalist id="st-models">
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
            </div>
          ) : null}
        </Section>

        <Section title="Pesquisa na web" icon="search" hint="A pesquisa busca anúncios públicos indexados e preços de referência. A cobertura é limitada e os dados podem estar desatualizados; sem pesquisa, o preço comparativo fica neutro.">
          <Field id="st-search" label="Serviço de pesquisa">
            <select id="st-search" value={draft.search.provider} onChange={(e) => patch((d) => ({ ...d, search: { provider: e.target.value as SettingsInput['search']['provider'] } }))}>
              <option value="none">Desativada</option>
              <option value="tavily">Tavily</option>
            </select>
          </Field>
          {draft.search.provider === 'tavily' && !secrets.search ? (
            <Notice tone="warn" title="Chave ausente">
              Guarde a chave do Tavily em "Credenciais" abaixo; sem ela a pesquisa de anúncios e referências não funciona.
            </Notice>
          ) : null}
        </Section>

        <Section title="Deslocamento" icon="clock" hint="Usado para estimar combustível até o anúncio. Pedágios nunca são estimados.">
          <div className="stack-sm">
            <strong className="fieldlabel">Origem padrão</strong>
            <OriginPicker idPrefix="st-origin" value={draft.travel.origin} onChange={(o) => patch((d) => ({ ...d, travel: { ...d.travel, origin: o } }))} />
          </div>
          <div className="fields fields--2">
            <Field id="st-cons" label="Consumo (km/l)" error={!(draft.travel.consumptionKmPerL > 0) ? 'Deve ser maior que zero.' : null}>
              <input id="st-cons" type="number" inputMode="decimal" min={0.1} step="0.1" value={draft.travel.consumptionKmPerL} onChange={(e) => patch((d) => ({ ...d, travel: { ...d.travel, consumptionKmPerL: numOrNull(e.target.value) ?? 0 } }))} />
            </Field>
            <Field id="st-fuel" label="Combustível (R$/l)" error={draft.travel.fuelPricePerL < 0 ? 'Não pode ser negativo.' : null}>
              <input id="st-fuel" type="number" inputMode="decimal" min={0} step="0.01" value={draft.travel.fuelPricePerL} onChange={(e) => patch((d) => ({ ...d, travel: { ...d.travel, fuelPricePerL: numOrNull(e.target.value) ?? 0 } }))} />
            </Field>
          </div>
          <Toggle id="st-round" checked={draft.travel.roundTrip} onChange={(v) => patch((d) => ({ ...d, travel: { ...d.travel, roundTrip: v } }))} label="Considerar ida e volta" hint="Dobra a distância no custo de combustível." />
        </Section>

        <Section title="Agendador" icon="play" hint="Executa os perfis ativos na frequência de cada um, enquanto o serviço estiver rodando.">
          <Toggle id="st-sched" checked={draft.schedulerEnabled} onChange={(v) => patch((d) => ({ ...d, schedulerEnabled: v }))} label="Executar perfis automaticamente" hint="Desligado, nada roda sozinho; o botão Executar agora continua funcionando." />
        </Section>

        <div className="formbar glass" role="group" aria-label="Salvar">
          <div className="formbar__msg">
            {error ? (
              <span className="formbar__err" role="alert">
                <Icon name="alert" size={16} /> {error}
              </span>
            ) : travelInvalid ? (
              <span className="formbar__err" role="alert">
                <Icon name="alert" size={16} /> Revise consumo e preço do combustível.
              </span>
            ) : dirty ? (
              <span className="muted small">Alterações não salvas</span>
            ) : (
              <span className="muted small">Tudo salvo</span>
            )}
          </div>
          <Button type="button" variant="ghost" disabled={!dirty || saving} onClick={() => { setDraft(JSON.parse(base) as SettingsInput); setModels({ status: 'idle', list: [] }); }}>
            Descartar
          </Button>
          <Button type="submit" variant="primary" icon="check" busy={saving} disabled={!dirty || travelInvalid}>
            {saving ? 'Salvando…' : 'Salvar configurações'}
          </Button>
        </div>
      </form>

      <div className="formgrid formgrid--after">
        <Section title="Credenciais" icon="key" hint="Guardadas com a proteção do usuário do Windows (DPAPI). O valor nunca volta para a tela; só se sabe se existe. Salvam na hora, sem o botão acima.">
          <ul className="secrets">
            {SECRETS.map((s) => (
              <SecretRow key={s.name} {...s} configured={secrets[s.name]} onChanged={setSecrets} />
            ))}
          </ul>
        </Section>

        <Section title="Dados locais" icon="shield" hint="Tudo fica neste computador. Faça uma cópia antes de atualizar o aplicativo.">
          <div className="row wrap">
            <Button icon="upload" busy={backup.status === 'busy'} onClick={() => void doBackup()}>
              Criar backup agora
            </Button>
          </div>
          {backup.status === 'ok' ? (
            <Notice tone="ok" role="status" title="Backup criado">
              <code className="path">{backup.text}</code>
            </Notice>
          ) : null}
          {backup.status === 'error' ? (
            <Notice tone="bad" role="alert" title="Não foi possível criar o backup">
              {backup.text}
            </Notice>
          ) : null}
        </Section>
      </div>
    </div>
  );
}
