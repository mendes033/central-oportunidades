import { formatBRL, formatDateTime, sourceLabel } from '../format';
import { hrefs } from '../hooks';
import type { Confidence, Listing, ListingState } from '../types';
import { cssVars, cx } from '../util';
import { CostSummary } from './Cost';
import { Icon } from './Icon';
import { PriceDelta, PriceSpark } from './PriceSpark';
import { Badge, IconButton } from './ui';

export const STATE_LABEL: Record<ListingState, string> = {
  new: 'Novo',
  favorite: 'Favorito',
  discarded: 'Descartado',
  purchased: 'Comprado',
};

export const CONFIDENCE_LABEL: Record<Confidence, string> = {
  low: 'Confiança baixa',
  medium: 'Confiança média',
  high: 'Confiança alta',
};

export function ScoreRing({ score, size = 'md' }: { score: number | null | undefined; size?: 'md' | 'lg' }) {
  const has = score !== null && score !== undefined;
  const clamped = has ? Math.max(0, Math.min(100, score)) : 0;
  return (
    <div
      className={cx('ring', `ring--${size}`, !has && 'ring--none')}
      style={cssVars({ '--p': clamped, '--hue': Math.round(clamped * 1.3) })}
      role="img"
      aria-label={has ? `Pontuação ${Math.round(score * 10) / 10} de 100` : 'Sem pontuação'}
    >
      <span className="ring__num">{has ? Math.round(score) : '—'}</span>
    </div>
  );
}

export function stateTone(s: ListingState): 'info' | 'warn' | 'neutral' | 'ok' {
  return s === 'new' ? 'info' : s === 'favorite' ? 'warn' : s === 'purchased' ? 'ok' : 'neutral';
}

export interface ListingCardProps {
  listing: Listing;
  selected: boolean;
  index: number;
  busy: string | null;
  onState: (l: Listing, s: ListingState) => void;
}

/** Linha do ranking. Todo texto do anúncio é renderizado como texto puro (nunca HTML). */
export function ListingCard({ listing: l, selected, index, busy, onState }: ListingCardProps) {
  const a = l.analysis;
  const over = (a?.costs.budget?.excess ?? 0) > 0;
  const cardBusy = busy !== null && busy.startsWith(`${l.id}:`);
  const toggle = (target: ListingState) => onState(l, l.state === target ? 'new' : target);

  return (
    <article
      className={cx('lcard glass', selected && 'is-selected', l.state === 'discarded' && 'is-discarded', over && 'is-over')}
      style={cssVars({ '--i': Math.min(index, 12) })}
    >
      <a className="lcard__main" href={hrefs.listing(l.profileId, l.id)} aria-current={selected ? 'true' : undefined}>
        <div className="lcard__rank">
          <ScoreRing score={a?.score} />
          <span className="lcard__rankno">{a?.rank != null ? `#${a.rank}` : 'sem rank'}</span>
        </div>
        <div className="lcard__body">
          <h3 className="lcard__title">{l.title}</h3>
          <p className="lcard__meta muted">
            {sourceLabel(l.source)}
            {l.location ? ` · ${l.location}` : ''} · coletado {formatDateTime(l.collectedAt)}
          </p>
          <div className="lcard__price">
            <span className="lcard__price-label muted">Anúncio</span>
            <strong>{formatBRL(l.price)}</strong>
            <PriceSpark points={l.priceHistory} />
            <PriceDelta points={l.priceHistory} />
          </div>
          {l.indexed ? (
            <p className="small muted">
              {l.price !== null ? 'Preço encontrado na busca na web; confirme no anúncio.' : 'Preço não encontrado na busca na web; confirme no anúncio.'}
              {l.location ? '' : ' Local não confirmado.'}
            </p>
          ) : null}
          {l.irrelevantReason ? (
            <p className="small muted" role="note">
              Ocultado automaticamente: {l.irrelevantReason}
            </p>
          ) : null}
          {a?.priceSuspicion ? (
            <p className="over" role="note" title={a.priceSuspicion}>
              <Icon name="alert" size={14} />
              Preço suspeito: confirme com o vendedor.
            </p>
          ) : null}
          {a ? (
            <CostSummary costs={a.costs} />
          ) : (
            <Badge tone="unknown" icon="question">
              {l.analysisOutdated ? 'Análise desatualizada (dados novos)' : 'Sem análise'}
            </Badge>
          )}
          <div className="lcard__tags">
            <Badge tone={stateTone(l.state)}>{STATE_LABEL[l.state]}</Badge>
            {a ? <Badge tone={a.confidence === 'high' ? 'ok' : a.confidence === 'low' ? 'warn' : 'neutral'}>{CONFIDENCE_LABEL[a.confidence]}</Badge> : null}
            {a && a.uncertainties.length > 0 ? (
              <Badge tone="warn" icon="question">
                {a.uncertainties.length} {a.uncertainties.length === 1 ? 'incerteza' : 'incertezas'}
              </Badge>
            ) : null}
          </div>
        </div>
        <span className="lcard__chev">
          <Icon name="chevron" size={18} />
        </span>
      </a>
      <div className="lcard__actions" role="group" aria-label={`Ações para ${l.title}`}>
        <IconButton
          icon="star"
          label={l.state === 'favorite' ? 'Remover dos favoritos' : 'Favoritar'}
          pressed={l.state === 'favorite'}
          busy={busy === `${l.id}:favorite`}
          disabled={cardBusy}
          onClick={() => toggle('favorite')}
        />
        <IconButton
          icon="bag"
          label={l.state === 'purchased' ? 'Desmarcar como comprado' : 'Marcar como comprado'}
          pressed={l.state === 'purchased'}
          busy={busy === `${l.id}:purchased`}
          disabled={cardBusy}
          onClick={() => toggle('purchased')}
        />
        <IconButton
          icon="trash"
          label={l.state === 'discarded' ? 'Restaurar anúncio' : 'Descartar anúncio'}
          pressed={l.state === 'discarded'}
          tone="danger"
          busy={busy === `${l.id}:discarded`}
          disabled={cardBusy}
          onClick={() => toggle('discarded')}
        />
      </div>
    </article>
  );
}
