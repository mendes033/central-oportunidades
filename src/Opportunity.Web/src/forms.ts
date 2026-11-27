import type { ImportInput, Profile, ProfileInput } from './types';

export function makeProfile(name: string, description: string, keywords: string, budget: number | null, frequency: number): ProfileInput {
  return {
    name,
    description,
    params: { keywords: keywords.split(',').map((x) => x.trim()).filter(Boolean), minPrice: null, maxPrice: null, location: null, radiusKm: null, mustHave: [], niceToHave: [], condition: 'any' },
    budgetTotal: budget,
    sources: ['manual', 'olx', 'facebook-marketplace'],
    frequencyMinutes: frequency,
    paused: false,
    ai: { provider: 'inherit', model: null },
    origin: null,
  };
}

/** Remove os campos calculados (id, execuções, contagens): o PUT/POST só aceita o que o usuário edita. */
export function toProfileInput(p: Profile | ProfileInput): ProfileInput {
  return {
    name: p.name,
    description: p.description,
    params: { ...p.params, keywords: [...p.params.keywords], mustHave: [...p.params.mustHave], niceToHave: [...p.params.niceToHave] },
    budgetTotal: p.budgetTotal,
    sources: [...p.sources],
    frequencyMinutes: p.frequencyMinutes,
    paused: p.paused,
    ai: { ...p.ai },
    origin: p.origin ? { ...p.origin } : null,
  };
}

/** Frequências oferecidas como atalho (a API aceita de 15 min a 30 dias). */
export const FREQUENCY_PRESETS: Array<{ minutes: number; label: string }> = [
  { minutes: 15, label: '15 min' },
  { minutes: 60, label: '1 h' },
  { minutes: 180, label: '3 h' },
  { minutes: 360, label: '6 h' },
  { minutes: 720, label: '12 h' },
  { minutes: 1440, label: 'Diária' },
  { minutes: 10080, label: 'Semanal' },
];
export const MIN_FREQUENCY = 15;
export const MAX_FREQUENCY = 60 * 24 * 30;

export type FieldErrors = Record<string, string>;

/** Espelha Store.ValidateProfile da API, com mensagens por campo para exibir ao lado do controle. */
export function validateProfile(p: ProfileInput): FieldErrors {
  const e: FieldErrors = {};
  if (!p.name.trim()) e.name = 'Dê um nome ao perfil.';
  else if (p.name.trim().length > 120) e.name = 'Use até 120 caracteres.';
  if (p.description.length > 4000) e.description = 'Descrição muito longa (máximo 4000 caracteres).';
  if (!Number.isFinite(p.frequencyMinutes) || p.frequencyMinutes < MIN_FREQUENCY || p.frequencyMinutes > MAX_FREQUENCY)
    e.frequencyMinutes = 'A frequência deve ficar entre 15 minutos e 30 dias (43200 min).';
  if (p.budgetTotal !== null && p.budgetTotal < 0) e.budgetTotal = 'O orçamento não pode ser negativo.';
  const { minPrice, maxPrice, radiusKm } = p.params;
  if (minPrice !== null && minPrice < 0) e.minPrice = 'Não pode ser negativo.';
  if (maxPrice !== null && maxPrice < 0) e.maxPrice = 'Não pode ser negativo.';
  if (minPrice !== null && maxPrice !== null && minPrice > maxPrice) e.maxPrice = 'O preço máximo deve ser maior ou igual ao mínimo.';
  if (radiusKm !== null && radiusKm < 0) e.radiusKm = 'Não pode ser negativo.';
  if (p.sources.length === 0) e.sources = 'Escolha ao menos uma fonte.';
  if (p.params.keywords.length > 40 || p.params.mustHave.length > 40 || p.params.niceToHave.length > 40) e.params = 'Listas muito longas (máximo 40 itens).';
  if (p.ai.provider !== 'inherit' && p.ai.model && !/^[\w.:/@+-]{1,100}$/.test(p.ai.model)) e.model = 'Nome de modelo inválido (letras, números e . : / @ + - _).';
  return e;
}

export function validateImport(i: ImportInput): FieldErrors {
  const e: FieldErrors = {};
  if (!i.title.trim()) e.title = 'Informe o título do anúncio.';
  if (i.price !== null && (i.price < 0 || i.price > 100_000_000)) e.price = 'Preço inválido.';
  if (i.url) {
    try {
      const u = new URL(i.url.trim());
      if (!/^https?:$/.test(u.protocol) || u.username || u.password) e.url = 'Use um link http(s) sem usuário e senha.';
    } catch {
      e.url = 'Link inválido. Cole o endereço completo (https://…).';
    }
  }
  return e;
}

/** Alterna uma fonte mantendo a ordem do catálogo. */
export function toggleSource(current: string[], id: string, on: boolean, order: string[]): string[] {
  const set = new Set(current);
  if (on) set.add(id);
  else set.delete(id);
  const known = order.filter((x) => set.has(x));
  return [...known, ...[...set].filter((x) => !order.includes(x))];
}

export function hasErrors(e: FieldErrors): boolean {
  return Object.keys(e).length > 0;
}
