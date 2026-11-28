import { useState } from 'react';
import type { ReactNode } from 'react';
import { toApiError } from '../api';
import { formatBRL, formatDate, formatDateTime, formatPct, safeUrl, sourceLabel } from '../format';
import { useApi } from '../hooks';
import { useListingActions } from '../listingActions';
import type { Analysis, Listing, RefCondition, RequirementStatus } from '../types';
import { cssVars, cx } from '../util';
import { CostBreakdown } from './Cost';
import { Icon } from './Icon';
import { CONFIDENCE_LABEL, ScoreRing, STATE_LABEL, stateTone } from './ListingCard';
import { PriceHistory } from './PriceSpark';
import { Badge, Button, ExternalLink, ListSkeleton, Notice } from './ui';
import type { IconName } from './Icon';

const REQ_LABEL: Record<RequirementStatus, string> = { met: 'Atende', unmet: 'Não atende', unknown: 'Desconhecido' };
const REQ_ICON: Record<RequirementStatus, IconName> = { met: 'check', unmet: 'x', unknown: 'question' };
const REF_COND_LABEL: Record<RefCondition, string> = { new: 'Novo', used: 'Usado', unknown: 'Condição desconhecida' };

function Panel({ title, icon, children, index = 0, wide = false }: { title: string; icon?: IconName; children: ReactNode; index?: number; wide?: boolean }) {
  return (
    <section className={cx('panel glass', wide && 'panel--wide')} style={cssVars({ '--i': index })}>
      <h3 className="panel__title">
        {icon ? <Icon name={icon} size={18} /> : null}
        {title}
      </h3>
      {children}
    </section>
  );
}

/** Avisos derivados dos custos. Os pedágios já aparecem no detalhamento de custos; aqui só o método de distância, sem repetir o que a API já avisou. */
export function syntheticWarnings(a: Analysis): string[] {
  const out: string[] = [];
  const said = a.warnings.join(' ').toLowerCase();
  if (a.costs.travel.method === 'straight-line' && !said.includes('linha reta')) {
    out.push('Distância em linha reta aproximada: pode subestimar a viagem real, pois estradas e desvios não são considerados.');
  } else if (a.costs.travel.method === 'unknown' && !said.includes('deslocamento')) {
    out.push('Deslocamento não calculado: o custo de viagem é desconhecido.');
  }
  return out;
}

function AnalysisHistory({ listing }: { listing: Listing }) {
  const { api } = useApi();
  const [state, setState] = useState<{ status: 'idle' | 'loading' | 'error' | 'done'; items: Analysis[]; message?: string }>({
    status: 'idle',
    items: [],
  });

  async function load() {
    setState({ status: 'loading', items: [] });
    try {
      const items = await api.listAnalyses(listing.profileId, listing.id);
      setState({ status: 'done', items });
    } catch (e) {
      setState({ status: 'error', items: [], message: toApiError(e).message });
    }
  }

  if (state.status === 'idle') {
    return (
      <Button icon="clock" onClick={() => void load()}>
        Ver versões anteriores da análise
      </Button>
    );
  }
  if (state.status === 'loading') return <ListSkeleton count={2} />;
  if (state.status === 'error') {
    return (
      <Notice tone="bad" role="alert" title="Não foi possível carregar o histórico">
        {state.message}{' '}
        <Button variant="ghost" onClick={() => void load()}>
          Tentar de novo
        </Button>
      </Notice>
    );
  }
  return (
    <ol className="versions">
      {state.items.map((v) => (
        <li key={v.id}>
          <strong>Versão {v.version}</strong> · {formatDateTime(v.createdAt)} · {v.provider === 'none' ? 'sem IA' : v.provider}
          {v.model ? ` (${v.model})` : ''} · pontuação {v.score === null ? 'indisponível' : Math.round(v.score * 10) / 10} · total{' '}
          {formatBRL(v.costs.total.value)}
        </li>
      ))}
    </ol>
  );
}

function AnalysisView({ listing, a }: { listing: Listing; a: Analysis }) {
  const warnings = [...a.warnings, ...syntheticWarnings(a)];
  return (
    <>
      <Panel title="Resumo da avaliação" icon="star" wide>
        <div className="summary">
          <ScoreRing score={a.score} size="lg" />
          <div className="summary__text">
            <div className="row wrap">
              {a.rank != null ? <Badge tone="info">Posição #{a.rank} no ranking</Badge> : null}
              <Badge tone={a.confidence === 'high' ? 'ok' : a.confidence === 'low' ? 'warn' : 'neutral'}>{CONFIDENCE_LABEL[a.confidence]}</Badge>
            </div>
            <p className="prose">{a.summary}</p>
            <p className="muted small">
              Análise v{a.version} · {formatDateTime(a.createdAt)} · {a.provider === 'none' ? 'sem IA (regras determinísticas)' : a.provider}
              {a.model ? ` · ${a.model}` : ''}
            </p>
          </div>
        </div>
      </Panel>

      {warnings.length > 0 ? (
        <section className="stack-sm detail__warnings" aria-label="Avisos">
          {warnings.map((w, i) => (
            <Notice key={i} tone="warn" role="note">
              {w}
            </Notice>
          ))}
        </section>
      ) : null}

      <Panel title="Custos" icon="bag" index={1}>
        <CostBreakdown costs={a.costs} />
        {a.suggestedMaxPrice != null ? (
          <p>Preço máximo estimado para o anúncio: <strong>{formatBRL(a.suggestedMaxPrice)}</strong>.
            Baseado na mediana comparável e no orçamento após melhorias e combustível; despesas desconhecidas, como pedágios, podem reduzir esse limite.</p>
        ) : <p className="muted small">Preço máximo não estimado: faltam comparáveis ou custos suficientes.</p>}
      </Panel>

      <Panel title="Como a pontuação foi composta" icon="sliders" index={2}>
        <ul className="components">
          {a.components.map((c) => {
            const pct = c.max > 0 ? Math.max(0, Math.min(100, (c.points / c.max) * 100)) : 0;
            return (
              <li key={c.key}>
                <div className="components__head">
                  <span>
                    {c.label}
                    {c.hasData === false ? <Badge tone="unknown">sem dados</Badge> : null}
                  </span>
                  <strong>
                    {Math.round(c.points * 10) / 10} / {c.max}
                  </strong>
                </div>
                <div
                  className="meter"
                  role="meter"
                  aria-label={c.label}
                  aria-valuemin={0}
                  aria-valuemax={c.max}
                  aria-valuenow={c.points}
                  aria-valuetext={`${c.points} de ${c.max} pontos`}
                >
                  <span className="meter__fill" style={cssVars({ '--w': `${pct}%` })} />
                </div>
                <p className="muted small">{c.note}</p>
              </li>
            );
          })}
        </ul>
      </Panel>

      <Panel title="Requisitos" icon="check" index={3}>
        {a.requirements.length === 0 ? (
          <p className="muted">Este perfil não tem requisitos obrigatórios.</p>
        ) : (
          <ul className="reqs">
            {a.requirements.map((r, i) => (
              <li key={`${r.text}-${i}`} className={cx('req', `req--${r.status}`)}>
                <span className="req__status">
                  <Icon name={REQ_ICON[r.status]} size={14} />
                  {REQ_LABEL[r.status]}
                </span>
                <span className="req__text">
                  {r.text}
                  {r.note ? <small className="muted"> — {r.note}</small> : null}
                </span>
              </li>
            ))}
          </ul>
        )}
        <p className="muted small">Requisitos não atendidos reduzem a pontuação, mas não eliminam o anúncio.</p>
      </Panel>

      {a.comparablePrice ? (
        <Panel title="Preço frente a comparáveis" icon="approx" index={4}>
          <p className="prose">
            Mediana de {a.comparablePrice.count} {a.comparablePrice.count === 1 ? 'referência' : 'referências'}:{' '}
            <strong>{formatBRL(a.comparablePrice.median)}</strong>
            {a.comparablePrice.deltaPct !== null ? (
              <>
                {' '}
                · este anúncio está <strong>{formatPct(a.comparablePrice.deltaPct)}</strong> em relação à mediana
              </>
            ) : null}
            .
          </p>
          {a.comparablePrice.count < 3 ? <p className="muted small">Poucas referências: a comparação é frágil.</p> : null}
        </Panel>
      ) : null}

      <Panel title="Incertezas" icon="question" index={5}>
        {a.uncertainties.length === 0 ? (
          <p className="muted">Nenhuma incerteza registrada pela análise.</p>
        ) : (
          <ul className="bullets">
            {a.uncertainties.map((u, i) => (
              <li key={i}>{u}</li>
            ))}
          </ul>
        )}
      </Panel>

      <Panel title="Referências e evidências" icon="link" index={6}>
        {a.references.length === 0 ? (
          <p className="muted">Nenhuma referência externa foi usada. A comparação de preço não tem evidência verificável.</p>
        ) : (
          <ul className="refs">
            {a.references.map((r, i) => (
              <li key={`${r.url}-${i}`} className="ref">
                <div className="ref__head">
                  <ExternalLink url={r.url}>{r.title}</ExternalLink>
                  <strong>{formatBRL(r.price)}</strong>
                </div>
                <p className="muted small">
                  {r.source} · <Badge tone={r.condition === 'unknown' ? 'unknown' : 'neutral'}>{REF_COND_LABEL[r.condition]}</Badge> · consultado em{' '}
                  {formatDate(r.retrievedAt)}
                </p>
                {r.attributes ? <p className="small">{r.attributes}</p> : null}
              </li>
            ))}
          </ul>
        )}
      </Panel>

      <Panel title="Histórico de análises" icon="clock" index={7} wide>
        <p className="muted small">Reanalisar cria uma nova versão e preserva as anteriores.</p>
        <AnalysisHistory listing={listing} />
      </Panel>
    </>
  );
}

/** Detalhe do anúncio. O conteúdo vem de terceiros: tudo é texto puro (React escapa), URLs só http/https. */
export function ListingDetail({ listing, onUpdated }: { listing: Listing; onUpdated: (l: Listing) => void }) {
  const actions = useListingActions(onUpdated);
  const a = listing.analysis;
  const imageLinks = listing.imageUrls.filter((u) => safeUrl(u) !== null);
  const rowBusy = actions.busy !== null && actions.busy.startsWith(`${listing.id}:`);
  const toggle = (target: Listing['state']) => void actions.setState(listing, listing.state === target ? 'new' : target);

  return (
    <article className="detail" aria-label={`Detalhe do anúncio: ${listing.title}`}>
      <header className="detail__head glass">
        <div className="row wrap">
          <Badge tone="neutral">{sourceLabel(listing.source)}</Badge>
          <Badge tone={stateTone(listing.state)}>{STATE_LABEL[listing.state]}</Badge>
        </div>
        <h2 className="detail__title">{listing.title}</h2>
        <p className="muted">
          {listing.location ? `${listing.location} · ` : ''}anúncio {formatBRL(listing.price)}
          {listing.indexed && listing.price !== null ? ' (preço encontrado, confirme no anúncio)' : ''} · coletado {formatDateTime(listing.collectedAt)} · visto pela
          primeira vez em {formatDate(listing.firstSeenAt)}
        </p>
        {listing.irrelevantReason ? (
          <p className="muted" role="note">
            Ocultado da lista principal automaticamente: {listing.irrelevantReason} Favoritar, comprar ou descartar mantém sua decisão.
          </p>
        ) : null}
        <div className="row wrap">
          <Button
            icon="star"
            aria-pressed={listing.state === 'favorite'}
            busy={actions.busy === `${listing.id}:favorite`}
            disabled={rowBusy}
            onClick={() => toggle('favorite')}
          >
            {listing.state === 'favorite' ? 'Favorito' : 'Favoritar'}
          </Button>
          <Button
            icon="bag"
            aria-pressed={listing.state === 'purchased'}
            busy={actions.busy === `${listing.id}:purchased`}
            disabled={rowBusy}
            onClick={() => toggle('purchased')}
          >
            {listing.state === 'purchased' ? 'Comprado' : 'Marcar comprado'}
          </Button>
          <Button
            icon="trash"
            variant="ghost"
            aria-pressed={listing.state === 'discarded'}
            busy={actions.busy === `${listing.id}:discarded`}
            disabled={rowBusy}
            onClick={() => toggle('discarded')}
          >
            {listing.state === 'discarded' ? 'Restaurar' : 'Descartar'}
          </Button>
          <Button
            icon="refresh"
            variant="primary"
            busy={actions.busy === `${listing.id}:reanalyze`}
            disabled={rowBusy}
            onClick={() => void actions.reanalyze(listing)}
          >
            {a ? 'Reanalisar' : 'Analisar'}
          </Button>
          {listing.url ? (
            <ExternalLink url={listing.url} className="btnlink">
              Abrir anúncio original
            </ExternalLink>
          ) : null}
        </div>
      </header>

      {a ? (
        <AnalysisView listing={listing} a={a} />
      ) : (
        <Notice tone="info" title={listing.analysisOutdated ? 'A análise anterior ficou desatualizada' : 'Este anúncio ainda não foi analisado'}>
          {listing.analysisOutdated
            ? 'Os dados do anúncio mudaram depois da última análise, então ela não é exibida nem entra no ranking. Use “Analisar” para gerar a avaliação atual; o histórico continua disponível.'
            : 'Sem análise não há pontuação, custo total nem referências. Use “Analisar” para gerar a primeira avaliação.'}
        </Notice>
      )}

      <Panel title="Dados do anúncio" icon="info" index={8} wide>
        <dl className="kv">
          <div>
            <dt>Preço anunciado</dt>
            <dd>
              {formatBRL(listing.price)}
              {listing.indexed ? (
                <small className="muted">
                  {listing.price !== null ? ' — preço encontrado na busca na web, confirme no anúncio' : ' — não encontrado na busca na web, confirme no anúncio'}
                </small>
              ) : null}
            </dd>
          </div>
          <div>
            <dt>Localização</dt>
            <dd>
              {listing.location ?? 'Desconhecida'}
              {listing.indexed && !listing.location ? <small className="muted"> — não confirmada</small> : null}
            </dd>
          </div>
          <div>
            <dt>Última vez visto</dt>
            <dd>{formatDateTime(listing.lastSeenAt)}</dd>
          </div>
          <div>
            <dt>Identificador na fonte</dt>
            <dd className="mono">{listing.sourceId}</dd>
          </div>
        </dl>
        <h4 className="subhead">Descrição (texto do vendedor, não confiável)</h4>
        {listing.description ? <p className="userText">{listing.description}</p> : <p className="muted">Sem descrição.</p>}
        {imageLinks.length > 0 ? (
          <>
            <h4 className="subhead">Imagens</h4>
            <ul className="bullets">
              {imageLinks.map((u, i) => (
                <li key={`${u}-${i}`}>
                  <ExternalLink url={u}>Imagem {i + 1}</ExternalLink>
                </li>
              ))}
            </ul>
            <p className="muted small">Imagens externas não são carregadas automaticamente por esta página.</p>
          </>
        ) : null}
      </Panel>

      <Panel title="Histórico de preço" icon="clock" index={9} wide>
        <PriceHistory points={listing.priceHistory} />
      </Panel>
    </article>
  );
}
