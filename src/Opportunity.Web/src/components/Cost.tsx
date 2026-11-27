import { formatBRL, formatDuration, formatKm } from '../format';
import type { Costs, Kind, TravelMethod } from '../types';
import { cx } from '../util';
import { Icon } from './Icon';
import type { IconName } from './Icon';

export const KIND_LABEL: Record<Kind, string> = {
  known: 'Conhecido',
  estimated: 'Estimado',
  unknown: 'Desconhecido',
};
const KIND_ICON: Record<Kind, IconName> = { known: 'check', estimated: 'approx', unknown: 'question' };

/**
 * Valor monetário com rótulo visual DISTINTO por tipo (não depende só de cor):
 * conhecido = selo cheio com check; estimado = "≈" + selo âmbar com ondas; desconhecido = tracejado com "?".
 * `null` nunca é "conhecido" nem zero.
 */
export function CostValue({ value, kind }: { value: number | null; kind: Kind }) {
  const effective: Kind = value === null ? 'unknown' : kind;
  return (
    <span className={cx('cost', `cost--${effective}`)} data-kind={effective}>
      <span className="cost__value">
        {effective === 'estimated' ? <span aria-hidden="true">≈ </span> : null}
        {value === null ? '—' : formatBRL(value)}
      </span>
      <span className="cost__tag">
        <Icon name={KIND_ICON[effective]} size={13} />
        {KIND_LABEL[effective]}
      </span>
    </span>
  );
}

const METHOD_LABEL: Record<TravelMethod, string> = {
  route: 'Rota calculada',
  'straight-line': 'Linha reta (aproximação)',
  unknown: 'Método desconhecido',
};

export function travelMethodLabel(m: TravelMethod): string {
  return METHOD_LABEL[m];
}

/** Resumo para o card do ranking: total + excesso de orçamento (o anúncio nunca é escondido). */
export function CostSummary({ costs }: { costs: Costs }) {
  const excess = costs.budget?.excess ?? 0;
  return (
    <div className="costsum">
      <CostValue value={costs.total.value} kind={costs.total.kind} />
      {costs.total.unknownParts.length > 0 ? (
        <span className="costsum__unk">+ sem: {costs.total.unknownParts.join(', ')}</span>
      ) : null}
      {excess > 0 ? (
        <span className="over" role="note">
          <Icon name="alert" size={14} />
          Excede o orçamento em {formatBRL(excess)}
        </span>
      ) : null}
    </div>
  );
}

/** Detalhamento completo: anúncio, melhorias, deslocamento, total e orçamento. */
export function CostBreakdown({ costs }: { costs: Costs }) {
  const { listing, upgrades, travel, total, budget } = costs;
  return (
    <div className="costs">
      <dl className="costs__list">
        <div className="costs__row">
          <dt>Anúncio</dt>
          <dd>
            <CostValue value={listing.value} kind={listing.kind} />
          </dd>
        </div>

        <div className="costs__row">
          <dt>Melhorias</dt>
          <dd>
            <CostValue value={upgrades.value} kind={upgrades.kind} />
            {upgrades.items.length > 0 ? (
              <ul className="costs__items">
                {upgrades.items.map((it, i) => (
                  <li key={`${it.name}-${i}`}>
                    <span>
                      {it.name}
                      {it.note ? <small className="muted"> — {it.note}</small> : null}
                    </span>
                    <CostValue value={it.value} kind={it.kind} />
                  </li>
                ))}
              </ul>
            ) : null}
          </dd>
        </div>

        <div className="costs__row">
          <dt>Deslocamento</dt>
          <dd>
            <CostValue value={travel.value} kind={travel.kind} />
            <p className="costs__meta">
              {formatKm(travel.distanceKm)} · {formatDuration(travel.durationMin)} · {travelMethodLabel(travel.method)}
            </p>
            {travel.note ? <p className="costs__meta">{travel.note}</p> : null}
            {!travel.tollsKnown ? (
              <p className="costs__meta costs__meta--warn">
                <Icon name="alert" size={14} /> Pedágios desconhecidos: não estão somados e não valem R$ 0,00.
              </p>
            ) : null}
          </dd>
        </div>

        <div className="costs__row costs__row--total">
          <dt>Custo total</dt>
          <dd>
            <CostValue value={total.value} kind={total.kind} />
            {total.unknownParts.length > 0 ? (
              <p className="costs__meta costs__meta--warn">
                <Icon name="question" size={14} /> Não inclui (desconhecido): {total.unknownParts.join(', ')}.
              </p>
            ) : null}
          </dd>
        </div>
      </dl>

      {budget ? (
        budget.excess > 0 ? (
          <div className="budget budget--over" role="note">
            <Icon name="alert" size={20} />
            <div>
              <strong>Excede o orçamento em {formatBRL(budget.excess)}</strong>
              <p className="muted">
                Limite de {formatBRL(budget.limit)}. O anúncio continua no ranking; a decisão é sua.
              </p>
            </div>
          </div>
        ) : (
          <div className="budget budget--ok">
            <Icon name="check" size={20} />
            <div>
              <strong>Dentro do orçamento</strong>
              <p className="muted">
                Limite de {formatBRL(budget.limit)}; sobram {formatBRL(budget.remaining)}.
                {total.unknownParts.length > 0 ? ' Itens desconhecidos podem alterar esse saldo.' : ''}
              </p>
            </div>
          </div>
        )
      ) : (
        <p className="muted">Este perfil não tem orçamento total definido.</p>
      )}
    </div>
  );
}
