import { useEffect, useMemo, useRef, useState } from 'react';
import { toApiError } from '../api';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Icon } from '../components/Icon';
import { ListingCard } from '../components/ListingCard';
import { ListingDetail } from '../components/ListingDetail';
import { profileStatusBadge, RunStatusBadge, RunTimes, SourceStatusList } from '../components/RunInfo';
import { useToast } from '../components/Toast';
import {
  Badge,
  Button,
  EmptyState,
  ErrorState,
  FilterChips,
  LinkButton,
  ListSkeleton,
  Notice,
  Segmented,
  Skeleton,
  Spinner,
} from '../components/ui';
import { formatBRL, formatFrequency } from '../format';
import { hrefs, isRunActive, navigate, useApi, useAsync, useProfiles } from '../hooks';
import { useListingActions } from '../listingActions';
import { useProfileActions } from '../profileActions';
import type { Api } from '../api';
import type { Listing, ListingFilter, ListingSort, Profile } from '../types';

// Inclui "irrelevant": o detalhe de um resultado ocultado automaticamente também precisa ser encontrado.
const STATES: ListingFilter[] = ['new', 'favorite', 'discarded', 'purchased', 'irrelevant'];

async function findListing(api: Api, profileId: number, listingId: number): Promise<Listing | null> {
  const lists = await Promise.all(STATES.map((s) => api.listListings(profileId, s, 'recent').catch(() => [] as Listing[])));
  return lists.flat().find((l) => l.id === listingId) ?? null;
}

const COND_LABEL = { any: 'novo ou usado', new: 'somente novo', used: 'somente usado' } as const;

function ParamSummary({ p }: { p: Profile }) {
  const { params } = p;
  const chips: string[] = [];
  if (params.keywords.length) chips.push(params.keywords.join(', '));
  if (params.minPrice !== null || params.maxPrice !== null) {
    chips.push(`preço ${params.minPrice !== null ? formatBRL(params.minPrice) : '…'} a ${params.maxPrice !== null ? formatBRL(params.maxPrice) : '…'}`);
  }
  if (params.location) chips.push(`${params.location}${params.radiusKm ? ` (${params.radiusKm} km)` : ''}`);
  chips.push(COND_LABEL[params.condition]);
  if (params.mustHave.length) chips.push(`${params.mustHave.length} requisito(s) obrigatório(s)`);
  return (
    <ul className="paramchips" aria-label="Parâmetros do perfil">
      {chips.map((c, i) => (
        <li key={i}>{c}</li>
      ))}
    </ul>
  );
}

export function ProfilePage({ id, listingId }: { id: number; listingId: number | null }) {
  const { api } = useApi();
  const { push } = useToast();
  const { profiles, loading: profilesLoading, error: profilesError, refresh } = useProfiles();
  const profile = profiles?.find((p) => p.id === id) ?? null;
  const pActions = useProfileActions();

  const [filter, setFilter] = useState<ListingFilter>('all');
  const [sort, setSort] = useState<ListingSort>('rank');
  const [overrides, setOverrides] = useState<Record<number, Listing>>({});
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [deleting, setDeleting] = useState(false);

  const list = useAsync(() => api.listListings(id, filter, sort), [api, id, filter, sort]);
  const listings = list.data ?? [];

  const fromList = listingId !== null ? listings.find((l) => l.id === listingId) : undefined;
  const needFallback = listingId !== null && list.data !== null && !fromList && !overrides[listingId];
  const fallback = useAsync(() => findListing(api, id, listingId ?? 0), [api, id, listingId, needFallback], needFallback);
  const selected: Listing | null = listingId !== null ? (overrides[listingId] ?? fromList ?? fallback.data ?? null) : null;

  const onUpdated = (l: Listing) => {
    setOverrides((o) => ({ ...o, [l.id]: l }));
    list.reload();
    void refresh();
  };
  const lActions = useListingActions(onUpdated);

  // Quando uma execução termina/muda, recarrega anúncios e descarta substituições locais.
  const runKey = profile?.lastRun ? `${profile.lastRun.id}:${profile.lastRun.status}` : '';
  const prevKey = useRef(runKey);
  useEffect(() => {
    if (prevKey.current !== runKey) {
      prevKey.current = runKey;
      list.reload();
      setOverrides({});
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [runKey]);

  const filterOptions = useMemo(
    () => [
      { value: 'all' as ListingFilter, label: 'Ativos' },
      { value: 'new' as ListingFilter, label: 'Novos', count: profile?.counts.new },
      { value: 'favorite' as ListingFilter, label: 'Favoritos', count: profile?.counts.favorite },
      { value: 'purchased' as ListingFilter, label: 'Comprados', count: profile?.counts.purchased },
      { value: 'discarded' as ListingFilter, label: 'Descartados', count: profile?.counts.discarded },
      // Só aparece quando há resultados ocultados: tipo ou região claramente fora do perfil (nada é apagado; é possível conferir o motivo).
      ...((profile?.counts.irrelevant ?? 0) > 0 || filter === 'irrelevant'
        ? [{ value: 'irrelevant' as ListingFilter, label: 'Ocultados (irrelevantes)', count: profile?.counts.irrelevant ?? 0 }]
        : []),
    ],
    [profile, filter],
  );

  async function doDelete() {
    setDeleting(true);
    try {
      await api.deleteProfile(id);
      push('Perfil excluído. Os anúncios coletados permanecem no banco local.', { tone: 'info' });
      setConfirmDelete(false);
      await refresh();
      navigate(hrefs.overview());
    } catch (e) {
      push(toApiError(e).message, { tone: 'bad' });
    } finally {
      setDeleting(false);
    }
  }

  if (!profile) {
    if (profilesLoading && profiles === null) {
      return (
        <div className="page">
          <Skeleton w="40%" h={36} />
          <ListSkeleton />
        </div>
      );
    }
    if (profilesError && profiles === null) {
      return (
        <div className="page">
          <ErrorState error={profilesError} onRetry={() => void refresh()} title="Não foi possível carregar o perfil" />
        </div>
      );
    }
    return (
      <div className="page">
        <EmptyState
          icon="question"
          title="Perfil não encontrado"
          action={
            <LinkButton href={hrefs.overview()} icon="back">
              Voltar à visão geral
            </LinkButton>
          }
        >
          Ele pode ter sido excluído. Cada perfil mantém seus próprios resultados e estados.
        </EmptyState>
      </div>
    );
  }

  const active = isRunActive(profile);
  const busyProfile = pActions.busy !== null && pActions.busy.startsWith(`${profile.id}:`);

  return (
    <div className="page">
      <header className="page__head">
        <div>
          <a className="backlink" href={hrefs.overview()}>
            <Icon name="back" size={16} /> Visão geral
          </a>
          <div className="row wrap">
            <h1>{profile.name}</h1>
            {profileStatusBadge(profile)}
          </div>
          {profile.description ? <p className="muted prose">{profile.description}</p> : null}
          <ParamSummary p={profile} />
        </div>
        <div className="row wrap page__actions">
          <Button variant="primary" icon="play" busy={pActions.busy === `${profile.id}:run` || active} disabled={busyProfile} onClick={() => void pActions.run(profile)}>
            {active ? 'Executando…' : 'Executar agora'}
          </Button>
          <Button icon={profile.paused ? 'play' : 'pause'} busy={pActions.busy === `${profile.id}:pause`} disabled={busyProfile} onClick={() => void pActions.togglePause(profile)}>
            {profile.paused ? 'Retomar' : 'Pausar'}
          </Button>
          <LinkButton href={hrefs.profileImport(profile.id)} icon="upload">
            Importar / buscar
          </LinkButton>
          <LinkButton href={hrefs.profileEdit(profile.id)} icon="edit">
            Editar
          </LinkButton>
          <Button icon="trash" variant="ghost" onClick={() => setConfirmDelete(true)}>
            Excluir
          </Button>
        </div>
      </header>

      {active ? (
        <Notice tone="info" role="status" title="Execução em andamento">
          <span className="row">
            <Spinner /> Processando a execução e avaliando os itens pendentes. Esta tela atualiza sozinha a cada 5 segundos.
          </span>
        </Notice>
      ) : null}

      <section className="runbar glass" aria-label="Execuções">
        <RunTimes profile={profile} />
        <div className="runbar__sources">
          <p className="small muted">
            {formatFrequency(profile.frequencyMinutes)} · orçamento {profile.budgetTotal !== null ? formatBRL(profile.budgetTotal) : 'não definido'} · IA:{' '}
            {profile.ai.provider === 'inherit' ? 'padrão das configurações' : profile.ai.provider}
            {profile.ai.model ? ` (${profile.ai.model})` : ''}
          </p>
          {profile.lastRun ? (
            <>
              <div className="row wrap"><RunStatusBadge run={profile.lastRun} />{profile.lastRun.summary ? <span className="small muted">{profile.lastRun.summary}</span> : null}</div>
              <SourceStatusList items={profile.lastRun.sourceStatus} />
            </>
          ) : <p className="small muted">Ainda sem execuções.</p>}
        </div>
      </section>

      <div className="split" data-has-detail={listingId !== null}>
        <section className="split__list" aria-label="Ranking de anúncios">
          <div className="toolbar">
            <FilterChips label="Filtrar por estado" value={filter} options={filterOptions} onChange={setFilter} />
            <Segmented
              label="Ordenar por"
              value={sort}
              onChange={setSort}
              options={[
                { value: 'rank', label: 'Ranking' },
                { value: 'price', label: 'Preço' },
                { value: 'recent', label: 'Recentes' },
              ]}
            />
          </div>

          {list.data === null && list.loading ? (
            <ListSkeleton />
          ) : list.error && list.data === null ? (
            <ErrorState error={list.error} onRetry={list.reload} title="Não foi possível carregar os anúncios" />
          ) : listings.length === 0 ? (
            <EmptyState
              icon="search"
              title={filter === 'all' ? 'Nenhum anúncio ainda' : 'Nenhum anúncio neste filtro'}
              action={
                filter === 'all' ? (
                  <div className="row wrap center">
                    <Button variant="primary" icon="play" busy={active} disabled={busyProfile} onClick={() => void pActions.run(profile)}>
                      Executar agora
                    </Button>
                    <LinkButton href={hrefs.profileImport(profile.id)} icon="upload">
                      Importar um anúncio
                    </LinkButton>
                  </div>
                ) : (
                  <Button onClick={() => setFilter('all')}>Ver ativos</Button>
                )
              }
            >
              {filter === 'all'
                ? 'Execute o perfil para pesquisar anúncios públicos indexados ou importe um anúncio. A busca pode não incluir todos os resultados e os dados podem estar desatualizados.'
                : 'Os estados são independentes por perfil. Troque o filtro para ver outros anúncios.'}
            </EmptyState>
          ) : (
            <div className={list.loading ? 'stack is-stale' : 'stack'} aria-busy={list.loading}>
              {list.error ? (
                <Notice tone="warn" role="alert">
                  Não foi possível atualizar: {list.error.message}
                </Notice>
              ) : null}
              {listings.map((l, i) => (
                <ListingCard
                  key={l.id}
                  listing={overrides[l.id] ?? l}
                  selected={l.id === listingId}
                  index={i}
                  busy={lActions.busy}
                  onState={(x, s) => void lActions.setState(x, s)}
                />
              ))}
              <p className="muted small center">
                <Badge tone="neutral">{listings.length}</Badge> {listings.length === 1 ? 'anúncio' : 'anúncios'} nesta visão. Anúncios acima do orçamento continuam listados e marcados.
              </p>
            </div>
          )}
        </section>

        <section className="split__detail" aria-label="Detalhe do anúncio">
          {listingId === null ? (
            <div className="empty glass detail-placeholder">
              <div className="empty__art" aria-hidden="true">
                <Icon name="chevron" size={28} />
              </div>
              <h3>Selecione um anúncio</h3>
              <p className="muted prose">A pontuação explicada, os custos, os requisitos e as referências aparecem aqui.</p>
            </div>
          ) : selected ? (
            <>
              <a className="backlink backlink--mobile" href={hrefs.profile(profile.id)}>
                <Icon name="back" size={16} /> Voltar ao ranking
              </a>
              <ListingDetail key={selected.id} listing={selected} onUpdated={onUpdated} />
            </>
          ) : list.data === null || fallback.loading ? (
            <ListSkeleton count={2} />
          ) : (
            <EmptyState
              icon="question"
              title="Anúncio não encontrado neste perfil"
              action={
                <LinkButton href={hrefs.profile(profile.id)} icon="back">
                  Voltar ao ranking
                </LinkButton>
              }
            >
              Ele pode pertencer a outro perfil ou ter sido removido. Perfis não compartilham estados.
            </EmptyState>
          )}
        </section>
      </div>

      <ConfirmDialog
        open={confirmDelete}
        title={`Excluir o perfil "${profile.name}"?`}
        confirmLabel="Excluir perfil"
        busy={deleting}
        onConfirm={() => void doDelete()}
        onCancel={() => setConfirmDelete(false)}
      >
        <p>
          Serão apagados o perfil e as associações dele com anúncios (estados, análises deste perfil). Os anúncios canônicos coletados não são apagados. Esta ação não pode ser desfeita.
        </p>
      </ConfirmDialog>
    </div>
  );
}
