// Formatação pt-BR. Regra central: null/undefined = DESCONHECIDO, nunca "R$ 0,00".

const brl = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' });
const num1 = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 1 });
const dateTime = new Intl.DateTimeFormat('pt-BR', { dateStyle: 'medium', timeStyle: 'short' });
const dateOnly = new Intl.DateTimeFormat('pt-BR', { dateStyle: 'medium' });
const rtf = new Intl.RelativeTimeFormat('pt-BR', { numeric: 'auto' });

export const UNKNOWN_LABEL = 'Desconhecido';

export function formatBRL(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return UNKNOWN_LABEL;
  return brl.format(value);
}

export function formatNumber(value: number | null | undefined, digits = 1): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—';
  return digits === 1 ? num1.format(value) : value.toLocaleString('pt-BR', { maximumFractionDigits: digits });
}

export function formatPct(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—';
  const sign = value > 0 ? '+' : '';
  return `${sign}${num1.format(value)}%`;
}

export function formatKm(value: number | null | undefined): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—';
  return `${num1.format(value)} km`;
}

export function formatDuration(min: number | null | undefined): string {
  if (min === null || min === undefined || !Number.isFinite(min)) return '—';
  const total = Math.round(min);
  if (total < 60) return `${total} min`;
  const h = Math.floor(total / 60);
  const m = total % 60;
  return m === 0 ? `${h} h` : `${h} h ${String(m).padStart(2, '0')} min`;
}

function parseDate(iso: string | null | undefined): Date | null {
  if (!iso) return null;
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? null : d;
}

export function formatDateTime(iso: string | null | undefined): string {
  const d = parseDate(iso);
  return d ? dateTime.format(d) : '—';
}

export function formatDate(iso: string | null | undefined): string {
  const d = parseDate(iso);
  return d ? dateOnly.format(d) : '—';
}

/** "há 5 min", "em 2 h", "ontem". Retorna "—" para null. */
export function formatRelative(iso: string | null | undefined, now: number = Date.now()): string {
  const d = parseDate(iso);
  if (!d) return '—';
  const diffSec = Math.round((d.getTime() - now) / 1000);
  const abs = Math.abs(diffSec);
  if (abs < 45) return diffSec <= 0 ? 'agora há pouco' : 'em instantes';
  if (abs < 3600) return rtf.format(Math.round(diffSec / 60), 'minute');
  if (abs < 86400) return rtf.format(Math.round(diffSec / 3600), 'hour');
  return rtf.format(Math.round(diffSec / 86400), 'day');
}

export function formatFrequency(min: number): string {
  if (min % 1440 === 0) return min === 1440 ? 'a cada 24 h' : `a cada ${min / 1440} dias`;
  if (min % 60 === 0) return `a cada ${min / 60} h`;
  return `a cada ${min} min`;
}

/** Só aceita http/https. Qualquer outro esquema (javascript:, data:, file:...) vira null. */
export function safeUrl(url: string | null | undefined): string | null {
  if (!url) return null;
  try {
    const u = new URL(url.trim());
    return u.protocol === 'http:' || u.protocol === 'https:' ? u.href : null;
  } catch {
    return null;
  }
}

/** Converte "3.500,00", "R$ 3500", "3500.5" em número. Vazio/ inválido => null. */
export function parsePtNumber(input: string): number | null {
  let s = input.replace(/R\$/gi, '').replace(/\s/g, '');
  if (!s) return null;
  if (s.includes(',')) s = s.replace(/\./g, '').replace(',', '.');
  else if (/^\d{1,3}(\.\d{3})+$/.test(s)) s = s.replace(/\./g, '');
  if (!/^-?\d+(\.\d+)?$/.test(s)) return null;
  const n = Number(s);
  return Number.isFinite(n) ? n : null;
}

export function splitLines(text: string): string[] {
  return text
    .split(/\r?\n/)
    .map((l) => l.trim())
    .filter(Boolean);
}

export function splitList(text: string): string[] {
  return text
    .split(/[,\n;]/)
    .map((l) => l.trim())
    .filter(Boolean);
}

export function sourceLabel(id: string): string {
  switch (id) {
    case 'olx':
      return 'OLX';
    case 'facebook-marketplace':
      return 'Facebook Marketplace';
    case 'manual':
      return 'Manual';
    default:
      return id;
  }
}
