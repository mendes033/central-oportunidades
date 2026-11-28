import { useState } from 'react';
import type { FormEvent } from 'react';
import { toApiError } from '../api';
import { Icon } from '../components/Icon';
import { useToast } from '../components/Toast';
import { Badge, Button, EmptyState, ErrorState, ExternalLink, Field, LinkButton, Notice, Section, Skeleton, describedBy, numOrNull } from '../components/ui';
import { formatBRL, sourceLabel } from '../format';
import { hasErrors, validateImport } from '../forms';
import type { FieldErrors } from '../forms';
import { hrefs, useApi, useAsync, useProfiles } from '../hooks';
import type { ImportInput, Listing } from '../types';

const EMPTY: ImportInput = { source: 'manual', title: '', url: null, price: null, location: null, description: null };

export function ImportPage({ id }: { id: number }) {
  const { api } = useApi();
  const { push } = useToast();
  const { profiles, loading: profilesLoading, refresh } = useProfiles();
  const profile = profiles?.find((p) => p.id === id) ?? null;

  const links = useAsync(() => api.searchLinks(id), [api, id]);
  const sources = useAsync(() => api.listSources(), [api]);

  const [form, setForm] = useState<ImportInput>(EMPTY);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [done, setDone] = useState<Listing | null>(null);

  const set = (p: Partial<ImportInput>) => setForm((f) => ({ ...f, ...p }));

  async function submit(e: FormEvent) {
    e.preventDefault();
    setSaveError(null);
    const errs = validateImport(form);
    setErrors(errs);
    if (hasErrors(errs)) return;
    setSaving(true);
    try {
      const listing = await api.importListing(id, { ...form, title: form.title.trim(), url: form.url?.trim() || null });
      setDone(listing);
      setForm((f) => ({ ...EMPTY, source: f.source }));
      push('Anúncio importado. A análise entra na fila de execução.');
      await refresh();
    } catch (err) {
      setSaveError(toApiError(err).message);
    } finally {
      setSaving(false);
    }
  }

  if (!profile) {
    if (profilesLoading) {
      return (
        <div className="page">
          <Skeleton w="40%" h={36} />
        </div>
      );
    }
    return (
      <div className="page">
        <EmptyState icon="question" title="Perfil não encontrado" action={<LinkButton href={hrefs.overview()} icon="back">Voltar à visão geral</LinkButton>}>
          Ele pode ter sido excluído.
        </EmptyState>
      </div>
    );
  }

  const profileSources = (sources.data ?? []).filter((s) => profile.sources.includes(s.id));

  return (
    <div className="page page--form">
      <header className="page__head">
        <div>
          <a className="backlink" href={hrefs.profile(id)}>
            <Icon name="back" size={16} /> {profile.name}
          </a>
          <h1>Importar anúncio</h1>
          <p className="muted prose">
            Além da busca por anúncios públicos indexados, você pode abrir os sites no navegador e importar um anúncio. Confira os dados no anúncio original: a disponibilidade e o preço podem mudar.
          </p>
        </div>
      </header>

      <div className="formgrid">
        <Section title="1. Abrir a busca no site" icon="external" hint="Os links abrem em outra aba, no seu navegador, com a sua sessão.">
          {links.loading && !links.data ? <Skeleton h={56} r={14} /> : null}
          {links.error ? <ErrorState error={links.error} onRetry={links.reload} title="Não foi possível montar os links de busca" /> : null}
          {links.data && links.data.links.length === 0 ? (
            <Notice tone="info">Nenhuma das fontes selecionadas tem link de busca. Cole os dados do anúncio no passo 2.</Notice>
          ) : null}
          {links.data && links.data.links.length > 0 ? (
            <ul className="linklist">
              {links.data.links.map((l) => (
                <li key={l.source}>
                  <ExternalLink url={l.url} className="linkcard">
                    <span className="linkcard__src">{sourceLabel(l.source)}</span>
                    <span className="linkcard__label">{l.label}</span>
                  </ExternalLink>
                </li>
              ))}
            </ul>
          ) : null}
          {profileSources.length > 0 ? (
            <ul className="srcnotes">
              {profileSources.map((s) => (
                <li key={s.id}>
                  <Badge tone={s.feasibility === 'viable' ? 'ok' : s.feasibility === 'limited' ? 'warn' : 'bad'}>{s.label}</Badge>
                  <span className="small muted">{s.note}</span>
                </li>
              ))}
            </ul>
          ) : null}
        </Section>

        <Section title="2. Colar os dados do anúncio" icon="upload" hint="Só o título é obrigatório. Sem preço, o custo fica desconhecido (nunca R$ 0,00).">
          {done ? (
            <Notice tone="ok" role="status" title="Anúncio importado">
              <p>
                <strong>{done.title}</strong> · {formatBRL(done.price)} · {sourceLabel(done.source)}
              </p>
              <p className="small">A avaliação roda na próxima execução da fila (alguns segundos). Importar o mesmo link de novo atualiza o preço e o histórico, sem duplicar.</p>
              <div className="row wrap">
                <LinkButton href={hrefs.listing(id, done.id)} icon="chevron" variant="primary">
                  Ver anúncio
                </LinkButton>
                <Button onClick={() => setDone(null)}>Importar outro</Button>
              </div>
            </Notice>
          ) : null}
          <form onSubmit={(e) => void submit(e)} noValidate className="fields fields--2">
            <Field id="im-src" label="Fonte">
              <select id="im-src" value={form.source} onChange={(e) => set({ source: e.target.value as ImportInput['source'] })}>
                <option value="manual">Outro / manual</option>
                <option value="olx">OLX</option>
                <option value="facebook-marketplace">Facebook Marketplace</option>
              </select>
            </Field>
            <Field id="im-price" label="Preço anunciado (R$)" error={errors.price}>
              <input id="im-price" type="number" inputMode="decimal" min={0} step="any" value={form.price ?? ''} aria-invalid={!!errors.price} aria-describedby={describedBy('im-price', null, errors.price)} onChange={(e) => set({ price: numOrNull(e.target.value) })} placeholder="Desconhecido" />
            </Field>
            <Field id="im-title" label="Título" error={errors.title} className="span-2">
              <input id="im-title" type="text" maxLength={300} value={form.title} aria-invalid={!!errors.title} aria-describedby={describedBy('im-title', null, errors.title)} onChange={(e) => set({ title: e.target.value })} />
            </Field>
            <Field id="im-url" label="Link do anúncio" hint="Opcional, mas permite deduplicar e abrir o original depois." error={errors.url} className="span-2">
              <input id="im-url" type="url" inputMode="url" value={form.url ?? ''} aria-invalid={!!errors.url} aria-describedby={describedBy('im-url', 'h', errors.url)} onChange={(e) => set({ url: e.target.value || null })} placeholder="https://" />
            </Field>
            <Field id="im-loc" label="Localização do anúncio" hint="Usada para estimar o deslocamento.">
              <input id="im-loc" type="text" value={form.location ?? ''} aria-describedby="im-loc-hint" onChange={(e) => set({ location: e.target.value || null })} placeholder="Cidade, UF" />
            </Field>
            <Field id="im-desc" label="Descrição" hint="Cole o texto do vendedor. É tratado como texto puro." className="span-2">
              <textarea id="im-desc" rows={6} value={form.description ?? ''} aria-describedby="im-desc-hint" onChange={(e) => set({ description: e.target.value || null })} />
            </Field>
            {saveError ? (
              <Notice tone="bad" role="alert" title="Não foi possível importar">
                {saveError}
              </Notice>
            ) : null}
            <div className="span-2 row wrap">
              <Button type="submit" variant="primary" icon="upload" busy={saving}>
                {saving ? 'Importando…' : 'Importar anúncio'}
              </Button>
              <LinkButton href={hrefs.profile(id)} variant="ghost">
                Voltar ao ranking
              </LinkButton>
            </div>
          </form>
        </Section>
      </div>
    </div>
  );
}
