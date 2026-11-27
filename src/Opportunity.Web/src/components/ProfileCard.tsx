import type { PointerEvent } from 'react';
import { formatBRL, formatFrequency } from '../format';
import { hrefs, isRunActive } from '../hooks';
import type { Profile } from '../types';
import { cssVars } from '../util';
import { AnimatedNumber } from './AnimatedNumber';
import { profileStatusBadge, RUN_LABEL, RunTimes, SourceStatusList } from './RunInfo';
import { Button, LinkButton } from './ui';

/** Spotlight que segue o ponteiro (react-bits-spotlight-card, adapt). Só atualiza variáveis CSS. */
export function onSpotlightMove(e: PointerEvent<HTMLElement>) {
  if (e.pointerType === 'touch') return;
  const r = e.currentTarget.getBoundingClientRect();
  e.currentTarget.style.setProperty('--mx', `${e.clientX - r.left}px`);
  e.currentTarget.style.setProperty('--my', `${e.clientY - r.top}px`);
}

export function ProfileCard({
  profile: p,
  index,
  busy,
  onRun,
  onTogglePause,
}: {
  profile: Profile;
  index: number;
  busy: string | null;
  onRun: (p: Profile) => void;
  onTogglePause: (p: Profile) => void;
}) {
  const active = isRunActive(p);
  return (
    <article className="pcard glass glass--spot" style={cssVars({ '--i': Math.min(index, 12) })} onPointerMove={onSpotlightMove}>
      <header className="pcard__head">
        <h3 className="pcard__title">
          <a href={hrefs.profile(p.id)}>{p.name}</a>
        </h3>
        {profileStatusBadge(p)}
      </header>
      <p className="pcard__desc muted">{p.description || 'Sem descrição.'}</p>

      <dl className="metrics">
        <div>
          <dt>Anúncios</dt>
          <dd>
            <AnimatedNumber value={p.counts.total} />
          </dd>
        </div>
        <div>
          <dt>Novos</dt>
          <dd className={p.counts.new > 0 ? 'is-hot' : undefined}>
            <AnimatedNumber value={p.counts.new} />
          </dd>
        </div>
        <div>
          <dt>Favoritos</dt>
          <dd>
            <AnimatedNumber value={p.counts.favorite} />
          </dd>
        </div>
      </dl>

      <RunTimes profile={p} />
      <p className="small muted">
        {formatFrequency(p.frequencyMinutes)}
        {p.budgetTotal !== null ? ` · orçamento ${formatBRL(p.budgetTotal)}` : ' · sem orçamento definido'}
      </p>

      {p.lastRun ? (
        <div className="pcard__run">
          <p className="small">
            <strong>{RUN_LABEL[p.lastRun.status]}</strong>
            {p.lastRun.summary ? ` — ${p.lastRun.summary}` : ''}
          </p>
          <SourceStatusList items={p.lastRun.sourceStatus} />
        </div>
      ) : null}

      <footer className="pcard__actions">
        <Button
          variant="primary"
          icon="play"
          busy={busy === `${p.id}:run` || active}
          disabled={busy !== null && busy.startsWith(`${p.id}:`)}
          onClick={() => onRun(p)}
        >
          {active ? 'Executando…' : 'Executar agora'}
        </Button>
        <Button
          icon={p.paused ? 'play' : 'pause'}
          busy={busy === `${p.id}:pause`}
          disabled={busy !== null && busy.startsWith(`${p.id}:`)}
          onClick={() => onTogglePause(p)}
        >
          {p.paused ? 'Retomar' : 'Pausar'}
        </Button>
        <LinkButton href={hrefs.profile(p.id)} icon="chevron" variant="ghost">
          Abrir
        </LinkButton>
      </footer>
    </article>
  );
}
