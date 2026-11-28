import { formatDateTime, formatRelative, sourceLabel } from '../format';
import type { Profile, Run, RunStatus, SourceRunStatus, SourceStatus } from '../types';
import { Badge } from './ui';
import type { Tone } from './ui';

export const RUN_LABEL: Record<RunStatus, string> = {
  pending: 'Na fila',
  running: 'Executando',
  succeeded: 'Concluída',
  partial: 'Concluída com falhas parciais',
  failed: 'Falhou',
  interrupted: 'Interrompida',
};
const RUN_TONE: Record<RunStatus, Tone> = { pending: 'info', running: 'info', succeeded: 'ok', partial: 'warn', failed: 'bad', interrupted: 'warn' };

export const SOURCE_LABEL: Record<SourceRunStatus, string> = {
  ok: 'pesquisada',
  partial: 'pesquisada, com leituras parciais',
  unavailable: 'indisponível',
  skipped: 'não pesquisada',
  error: 'com erro',
};
const SOURCE_TONE: Record<SourceRunStatus, Tone> = { ok: 'ok', partial: 'warn', unavailable: 'bad', skipped: 'neutral', error: 'bad' };

export function RunStatusBadge({ run }: { run: Run | null }) {
  if (!run) return <Badge tone="neutral">Nunca executado</Badge>;
  return <Badge tone={RUN_TONE[run.status]}>{RUN_LABEL[run.status]}</Badge>;
}

export function profileStatusBadge(p: Profile) {
  if (p.lastRun && (p.lastRun.status === 'running' || p.lastRun.status === 'pending')) {
    return <Badge tone="info" icon="refresh">{RUN_LABEL[p.lastRun.status]}</Badge>;
  }
  if (p.paused) return <Badge tone="warn" icon="pause">Pausado</Badge>;
  return <Badge tone="ok" icon="play">Ativo</Badge>;
}

export function isSourceProblem(s: SourceStatus): boolean {
  return s.status === 'unavailable' || s.status === 'error' || s.status === 'partial';
}

/**
 * Status por fonte da última execução. Nome e status ficam sempre visíveis (em texto, não só cor);
 * a mensagem completa fica num <details> nativo, fechado por padrão, para não empurrar a lista de anúncios.
 */
export function SourceStatusList({ items }: { items: SourceStatus[] }) {
  if (items.length === 0) return <p className="muted small">Sem informação por fonte.</p>;
  return (
    <ul className="srcstat">
      {items.map((s) => (
        <li key={s.source} className={isSourceProblem(s) ? 'srcstat__item is-problem' : 'srcstat__item'}>
          <Badge tone={SOURCE_TONE[s.status]} icon={isSourceProblem(s) ? 'alert' : s.status === 'ok' ? 'check' : 'dot'}>
            {sourceLabel(s.source)}: {s.source === 'manual' && s.status === 'ok' ? 'disponível' : SOURCE_LABEL[s.status]}
          </Badge>
          {s.message ? (
            <details className="srcstat__details">
              <summary>
                <span className="srcstat__summary-text">Detalhes de {sourceLabel(s.source)}</span>
              </summary>
              <p className="srcstat__message small">{s.message}</p>
            </details>
          ) : null}
        </li>
      ))}
    </ul>
  );
}

export function RunTimes({ profile }: { profile: Profile }) {
  return (
    <dl className="runtimes">
      <div>
        <dt>Última execução</dt>
        <dd title={formatDateTime(profile.lastRunAt)}>{profile.lastRunAt ? formatRelative(profile.lastRunAt) : 'Nunca'}</dd>
      </div>
      <div>
        <dt>Próxima execução</dt>
        <dd title={formatDateTime(profile.nextRunAt)}>
          {profile.paused ? 'Pausado' : profile.nextRunAt ? formatRelative(profile.nextRunAt) : 'Não agendada'}
        </dd>
      </div>
    </dl>
  );
}
