import type { ButtonHTMLAttributes, CSSProperties, ReactNode } from 'react';
import type { ApiError } from '../api';
import { safeUrl } from '../format';
import { cssVars, cx } from '../util';
import { Icon } from './Icon';
import type { IconName } from './Icon';

// ---------- Spinner (animate-ui-spinner, adapt) ----------
export function Spinner({ label }: { label?: string }) {
  return (
    <span className="spinner" role={label ? 'status' : undefined} aria-label={label}>
      <span className="spinner__ring" aria-hidden="true" />
    </span>
  );
}

// ---------- Button (shadcn-button, adapt) ----------
export interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: 'primary' | 'soft' | 'ghost' | 'danger';
  busy?: boolean;
  icon?: IconName;
}

export function Button({
  variant = 'soft',
  busy = false,
  icon,
  children,
  className,
  disabled,
  type = 'button',
  ...rest
}: ButtonProps) {
  return (
    <button
      type={type}
      className={cx('btn', `btn--${variant}`, busy && 'is-busy', className)}
      disabled={disabled || busy}
      aria-busy={busy || undefined}
      {...rest}
    >
      {busy ? <Spinner /> : icon ? <Icon name={icon} /> : null}
      {children ? <span>{children}</span> : null}
    </button>
  );
}

/** Link com aparência de botão (navegação por hash interna). */
export function LinkButton({
  href,
  icon,
  variant = 'soft',
  children,
  className,
}: {
  href: string;
  icon?: IconName;
  variant?: ButtonProps['variant'];
  children: ReactNode;
  className?: string;
}) {
  return (
    <a className={cx('btn', `btn--${variant}`, className)} href={href}>
      {icon ? <Icon name={icon} /> : null}
      <span>{children}</span>
    </a>
  );
}

export interface IconButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  icon: IconName;
  label: string;
  pressed?: boolean;
  busy?: boolean;
  tone?: 'default' | 'danger';
}

export function IconButton({ icon, label, pressed, busy, tone = 'default', className, disabled, ...rest }: IconButtonProps) {
  return (
    <button
      type="button"
      className={cx('iconbtn', tone === 'danger' && 'iconbtn--danger', pressed && 'is-on', className)}
      aria-label={label}
      title={label}
      aria-pressed={pressed}
      aria-busy={busy || undefined}
      {...rest}
      disabled={busy || disabled}
    >
      {busy ? <Spinner /> : <Icon name={icon} />}
    </button>
  );
}

// ---------- Badge (cult-ui-status-badge, adapt) ----------
export type Tone = 'neutral' | 'ok' | 'warn' | 'bad' | 'info' | 'unknown';

export function Badge({ tone = 'neutral', icon, children }: { tone?: Tone; icon?: IconName; children: ReactNode }) {
  return (
    <span className={cx('badge', `badge--${tone}`)}>
      {icon ? <Icon name={icon} size={14} /> : null}
      <span>{children}</span>
    </span>
  );
}

// ---------- Skeleton (shadcn-skeleton, adapt) ----------
export function Skeleton({ w, h, r, className }: { w?: string | number; h?: string | number; r?: string | number; className?: string }) {
  const style: CSSProperties = { width: w, height: h, borderRadius: r };
  return <span className={cx('skeleton', className)} style={style} aria-hidden="true" />;
}

export function LoadingRegion({ label = 'Carregando…', children }: { label?: string; children: ReactNode }) {
  return (
    <div role="status" aria-busy="true" aria-live="polite">
      <span className="sr-only">{label}</span>
      {children}
    </div>
  );
}

export function CardsSkeleton({ count = 3 }: { count?: number }) {
  return (
    <LoadingRegion label="Carregando perfis…">
      <div className="cards-grid">
        {Array.from({ length: count }, (_, i) => (
          <div key={i} className="glass card-skel" style={cssVars({ '--i': i })}>
            <Skeleton w="55%" h={20} />
            <Skeleton w="90%" h={12} />
            <Skeleton w="70%" h={12} />
            <div className="row">
              <Skeleton w={64} h={28} r={14} />
              <Skeleton w={64} h={28} r={14} />
              <Skeleton w={64} h={28} r={14} />
            </div>
          </div>
        ))}
      </div>
    </LoadingRegion>
  );
}

export function ListSkeleton({ count = 4 }: { count?: number }) {
  return (
    <LoadingRegion label="Carregando anúncios…">
      <div className="stack">
        {Array.from({ length: count }, (_, i) => (
          <div key={i} className="glass card-skel" style={cssVars({ '--i': i })}>
            <div className="row">
              <Skeleton w={56} h={56} r="50%" />
              <div className="grow stack-sm">
                <Skeleton w="70%" h={16} />
                <Skeleton w="40%" h={12} />
              </div>
            </div>
          </div>
        ))}
      </div>
    </LoadingRegion>
  );
}

// ---------- Estado vazio (kokonut-empty-state, adapt) ----------
export function EmptyState({
  icon = 'search',
  title,
  children,
  action,
}: {
  icon?: IconName;
  title: string;
  children?: ReactNode;
  action?: ReactNode;
}) {
  return (
    <div className="empty glass">
      <div className="empty__art" aria-hidden="true">
        <Icon name={icon} size={28} />
      </div>
      <h3>{title}</h3>
      {children ? <p className="muted prose">{children}</p> : null}
      {action ? <div className="empty__action">{action}</div> : null}
    </div>
  );
}

export function ErrorState({ error, onRetry, title = 'Algo deu errado' }: { error: ApiError | Error; onRetry?: () => void; title?: string }) {
  return (
    <div className="empty empty--error glass" role="alert">
      <div className="empty__art" aria-hidden="true">
        <Icon name="alert" size={28} />
      </div>
      <h3>{title}</h3>
      <p className="muted prose">{error.message}</p>
      {onRetry ? (
        <div className="empty__action">
          <Button icon="refresh" onClick={onRetry}>
            Tentar de novo
          </Button>
        </div>
      ) : null}
    </div>
  );
}

// ---------- Aviso em linha ----------
export function Notice({
  tone = 'info',
  title,
  children,
  role,
}: {
  tone?: 'info' | 'warn' | 'bad' | 'ok';
  title?: string;
  children?: ReactNode;
  role?: 'alert' | 'status' | 'note';
}) {
  const icon: IconName = tone === 'ok' ? 'check' : tone === 'info' ? 'info' : 'alert';
  return (
    <div className={cx('notice', `notice--${tone}`)} role={role}>
      <Icon name={icon} size={20} />
      <div>
        {title ? <strong>{title}</strong> : null}
        {children ? <div className={title ? 'notice__body' : undefined}>{children}</div> : null}
      </div>
    </div>
  );
}

// ---------- Campo de formulário (shadcn-input, adapt) ----------
export function describedBy(id: string, hint?: string | null, error?: string | null): string | undefined {
  const ids = [hint ? `${id}-hint` : null, error ? `${id}-err` : null].filter(Boolean);
  return ids.length ? ids.join(' ') : undefined;
}

export function Field({
  id,
  label,
  hint,
  error,
  children,
  className,
}: {
  id: string;
  label: string;
  hint?: string | null;
  error?: string | null;
  children: ReactNode;
  className?: string;
}) {
  return (
    <div className={cx('field', error && 'field--error', className)}>
      <label htmlFor={id}>{label}</label>
      {children}
      {hint ? (
        <p className="field__hint" id={`${id}-hint`}>
          {hint}
        </p>
      ) : null}
      {error ? (
        <p className="field__error" id={`${id}-err`}>
          {error}
        </p>
      ) : null}
    </div>
  );
}

// ---------- Controle segmentado com indicador deslizante (shadcn-tabs + animate-ui-highlight, adapt) ----------
export function Segmented<T extends string>({
  label,
  value,
  options,
  onChange,
}: {
  label: string;
  value: T;
  options: Array<{ value: T; label: string }>;
  onChange: (v: T) => void;
}) {
  const idx = Math.max(
    0,
    options.findIndex((o) => o.value === value),
  );
  return (
    <div className="segmented" role="group" aria-label={label} style={cssVars({ '--n': options.length, '--idx': idx })}>
      <span className="segmented__thumb" aria-hidden="true" />
      {options.map((o) => (
        <button key={o.value} type="button" aria-pressed={o.value === value} onClick={() => onChange(o.value)}>
          {o.label}
        </button>
      ))}
    </div>
  );
}

// ---------- Chips de filtro ----------
export function FilterChips<T extends string>({
  label,
  value,
  options,
  onChange,
}: {
  label: string;
  value: T;
  options: Array<{ value: T; label: string; count?: number }>;
  onChange: (v: T) => void;
}) {
  return (
    <div className="chips" role="group" aria-label={label}>
      {options.map((o) => (
        <button key={o.value} type="button" className="chip" aria-pressed={o.value === value} onClick={() => onChange(o.value)}>
          {o.label}
          {o.count !== undefined ? <span className="chip__count">{o.count}</span> : null}
        </button>
      ))}
    </div>
  );
}

// ---------- Link externo seguro: somente http/https ----------
export function ExternalLink({ url, children, className }: { url: string | null | undefined; children: ReactNode; className?: string }) {
  const safe = safeUrl(url);
  if (!safe) {
    return (
      <span className={cx('muted', className)} title="Endereço inválido ou não permitido (somente http/https).">
        {children}
      </span>
    );
  }
  return (
    <a className={cx('link', className)} href={safe} target="_blank" rel="noopener noreferrer">
      {children}
      <Icon name="external" size={14} />
      <span className="sr-only"> (abre em nova aba)</span>
    </a>
  );
}


// ---------- Interruptor (shadcn-switch, adapt): checkbox nativo com role=switch ----------
export function Toggle({
  id,
  checked,
  onChange,
  label,
  hint,
  disabled,
}: {
  id: string;
  checked: boolean;
  onChange: (v: boolean) => void;
  label: string;
  hint?: string;
  disabled?: boolean;
}) {
  return (
    <div className="toggle">
      <input id={id} type="checkbox" role="switch" checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} aria-describedby={hint ? `${id}-hint` : undefined} />
      <label htmlFor={id}>
        <span className="toggle__track" aria-hidden="true">
          <span className="toggle__thumb" />
        </span>
        <span className="toggle__text">
          <strong>{label}</strong>
          {hint ? (
            <small className="muted" id={`${id}-hint`}>
              {hint}
            </small>
          ) : null}
        </span>
      </label>
    </div>
  );
}

/** Cartão de seção de formulário/configuração. */
export function Section({ title, icon, hint, children, className }: { title: string; icon?: IconName; hint?: string; children: ReactNode; className?: string }) {
  return (
    <section className={cx('panel glass section', className)}>
      <header className="section__head">
        <h2 className="section__title">
          {icon ? <Icon name={icon} size={20} /> : null}
          {title}
        </h2>
        {hint ? <p className="muted small">{hint}</p> : null}
      </header>
      <div className="section__body">{children}</div>
    </section>
  );
}

/** Converte o texto de um <input type=number> em número, ou null quando vazio. */
export function numOrNull(s: string): number | null {
  if (s.trim() === '') return null;
  const n = Number(s);
  return Number.isFinite(n) ? n : null;
}
