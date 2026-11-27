import { useMemo } from 'react';
import { AnimatedNumber } from '../components/AnimatedNumber';
import { Icon } from '../components/Icon';
import type { IconName } from '../components/Icon';
import { ProfileCard } from '../components/ProfileCard';
import { isSourceProblem } from '../components/RunInfo';
import { CardsSkeleton, EmptyState, ErrorState, LinkButton, Notice } from '../components/ui';
import { sourceLabel } from '../format';
import { hrefs, useProfiles } from '../hooks';
import { useProfileActions } from '../profileActions';
import { cssVars } from '../util';

function StatCard({ label, value, icon, index, tone }: { label: string; value: number; icon: IconName; index: number; tone?: 'warn' }) {
  // kokonut-dashboard-card (adapt): métrica + contador animado
  return (
    <div className={tone === 'warn' && value > 0 ? 'stat glass is-warn' : 'stat glass'} style={cssVars({ '--i': index })}>
      <span className="stat__icon">
        <Icon name={icon} size={20} />
      </span>
      <div>
        <p className="stat__label">{label}</p>
        <p className="stat__value">
          <AnimatedNumber value={value} />
        </p>
      </div>
    </div>
  );
}

export function OverviewPage() {
  const { profiles, error, loading, refresh } = useProfiles();
  const actions = useProfileActions();

  const summary = useMemo(() => {
    const list = profiles ?? [];
    const problems = list.flatMap((p) =>
      (p.lastRun?.sourceStatus ?? []).filter(isSourceProblem).map((s) => ({ profile: p.name, profileId: p.id, ...s })),
    );
    return {
      active: list.filter((p) => !p.paused).length,
      total: list.reduce((n, p) => n + p.counts.total, 0),
      fresh: list.reduce((n, p) => n + p.counts.new, 0),
      favorite: list.reduce((n, p) => n + p.counts.favorite, 0),
      problems,
    };
  }, [profiles]);

  return (
    <div className="page">
      <header className="page__head">
        <div>
          <p className="eyebrow">Central de Oportunidades</p>
          <h1>Visão geral</h1>
          <p className="muted prose">Todos os perfis de busca, a última e a próxima execução e as fontes que precisam de atenção.</p>
        </div>
        <LinkButton href={hrefs.profileNew()} icon="plus" variant="primary">
          Novo perfil
        </LinkButton>
      </header>

      {loading && profiles === null ? (
        <CardsSkeleton count={3} />
      ) : error && profiles === null ? (
        <ErrorState error={error} onRetry={() => void refresh()} title="Não foi possível carregar os perfis" />
      ) : profiles && profiles.length === 0 ? (
        <EmptyState
          icon="plus"
          title="Nenhum perfil ainda"
          action={
            <LinkButton href={hrefs.profileNew()} icon="plus" variant="primary">
              Criar o primeiro perfil
            </LinkButton>
          }
        >
          Um perfil descreve o que você procura (em linguagem natural), o orçamento total e as fontes. A Central acompanha os anúncios e avalia cada oportunidade.
        </EmptyState>
      ) : (
        <>
          {error ? (
            <Notice tone="warn" role="alert" title="Atualização falhou">
              {error.message} Os dados abaixo podem estar desatualizados.
            </Notice>
          ) : null}

          <section className="stats" aria-label="Resumo geral">
            <StatCard label="Perfis ativos" value={summary.active} icon="play" index={0} />
            <StatCard label="Anúncios acompanhados" value={summary.total} icon="bag" index={1} />
            <StatCard label="Novos para ver" value={summary.fresh} icon="star" index={2} />
            <StatCard label="Favoritos" value={summary.favorite} icon="check" index={3} />
            <StatCard label="Fontes com problema" value={summary.problems.length} icon="alert" index={4} tone="warn" />
          </section>

          {summary.problems.length > 0 ? (
            <Notice tone="warn" title="Fontes indisponíveis ou com erro">
              <ul className="bullets">
                {summary.problems.map((s) => (
                  <li key={`${s.profileId}-${s.source}`}>
                    <a href={hrefs.profile(s.profileId)}>{s.profile}</a>: {sourceLabel(s.source)} — {s.message || 'sem detalhes'}
                  </li>
                ))}
              </ul>
              <p className="small">Resultados já coletados continuam disponíveis; as outras fontes seguem funcionando.</p>
            </Notice>
          ) : null}

          <section className="cards-grid" aria-label="Perfis de busca">
            {(profiles ?? []).map((p, i) => (
              <ProfileCard key={p.id} profile={p} index={i} busy={actions.busy} onRun={(x) => void actions.run(x)} onTogglePause={(x) => void actions.togglePause(x)} />
            ))}
          </section>
        </>
      )}
    </div>
  );
}
