import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { ApiError, toApiError } from './api';
import type { Api } from './api';
import type { Profile } from './types';

// ---------- contexto de API ----------

export interface ApiCtx {
  api: Api;
  isDemo: boolean;
}
export const ApiContext = createContext<ApiCtx | null>(null);

export function useApi(): ApiCtx {
  const c = useContext(ApiContext);
  if (!c) throw new Error('ApiContext ausente');
  return c;
}

// ---------- movimento reduzido ----------

export function usePrefersReducedMotion(): boolean {
  const [reduced, setReduced] = useState<boolean>(() =>
    typeof window !== 'undefined' && !!window.matchMedia
      ? window.matchMedia('(prefers-reduced-motion: reduce)').matches
      : false,
  );
  useEffect(() => {
    if (typeof window === 'undefined' || !window.matchMedia) return;
    const mq = window.matchMedia('(prefers-reduced-motion: reduce)');
    const onChange = () => setReduced(mq.matches);
    mq.addEventListener('change', onChange);
    return () => mq.removeEventListener('change', onChange);
  }, []);
  return reduced;
}

// ---------- tema ----------

export type Theme = 'light' | 'dark';
const THEME_KEY = 'central.theme';

function readStoredTheme(): Theme | null {
  try {
    const v = localStorage.getItem(THEME_KEY);
    return v === 'light' || v === 'dark' ? v : null;
  } catch {
    return null;
  }
}

function systemTheme(): Theme {
  return typeof window !== 'undefined' && window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches
    ? 'dark'
    : 'light';
}

export function useTheme(): { theme: Theme; toggle: () => void } {
  const [stored, setStored] = useState<Theme | null>(readStoredTheme);
  const [system, setSystem] = useState<Theme>(systemTheme);

  useEffect(() => {
    if (typeof window === 'undefined' || !window.matchMedia) return;
    const mq = window.matchMedia('(prefers-color-scheme: dark)');
    const onChange = () => setSystem(mq.matches ? 'dark' : 'light');
    mq.addEventListener('change', onChange);
    return () => mq.removeEventListener('change', onChange);
  }, []);

  const theme: Theme = stored ?? system;

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
  }, [theme]);

  const toggle = useCallback(() => {
    const next: Theme = theme === 'dark' ? 'light' : 'dark';
    setStored(next);
    try {
      localStorage.setItem(THEME_KEY, next);
    } catch {
      /* sem armazenamento: vale só para esta sessão */
    }
  }, [theme]);

  return { theme, toggle };
}

// ---------- roteamento por hash ----------

export type Route =
  | { name: 'overview' }
  | { name: 'settings' }
  | { name: 'profile-new' }
  | { name: 'profile'; id: number; listingId: number | null }
  | { name: 'profile-edit'; id: number }
  | { name: 'profile-import'; id: number }
  | { name: 'not-found' };

function posInt(s: string | undefined): number | null {
  if (!s || !/^\d+$/.test(s)) return null;
  const n = Number(s);
  return n > 0 ? n : null;
}

export function parseHash(hash: string): Route {
  const path = hash.replace(/^#/, '').split('?')[0] ?? '';
  const seg = path.split('/').filter(Boolean);
  if (seg.length === 0) return { name: 'overview' };
  if (seg[0] === 'settings' && seg.length === 1) return { name: 'settings' };
  if (seg[0] === 'profile') {
    if (seg[1] === 'new' && seg.length === 2) return { name: 'profile-new' };
    const id = posInt(seg[1]);
    if (id !== null) {
      if (seg.length === 2) return { name: 'profile', id, listingId: null };
      if (seg.length === 3 && seg[2] === 'edit') return { name: 'profile-edit', id };
      if (seg.length === 3 && seg[2] === 'import') return { name: 'profile-import', id };
      if (seg.length === 4 && seg[2] === 'listing') {
        const listingId = posInt(seg[3]);
        if (listingId !== null) return { name: 'profile', id, listingId };
      }
    }
  }
  return { name: 'not-found' };
}

export const hrefs = {
  overview: () => '#/',
  settings: () => '#/settings',
  profileNew: () => '#/profile/new',
  profile: (id: number) => `#/profile/${id}`,
  profileEdit: (id: number) => `#/profile/${id}/edit`,
  profileImport: (id: number) => `#/profile/${id}/import`,
  listing: (id: number, listingId: number) => `#/profile/${id}/listing/${listingId}`,
};

export function navigate(hash: string): void {
  window.location.hash = hash;
}

export function useHashRoute(): Route {
  const [route, setRoute] = useState<Route>(() => parseHash(window.location.hash));
  useEffect(() => {
    const onChange = () => setRoute(parseHash(window.location.hash));
    window.addEventListener('hashchange', onChange);
    return () => window.removeEventListener('hashchange', onChange);
  }, []);
  return route;
}

// ---------- carregamento assíncrono ----------

export interface AsyncState<T> {
  data: T | null;
  error: ApiError | null;
  /** true durante qualquer carga (inclusive recarga). Use `data === null` para decidir skeleton. */
  loading: boolean;
  reload: () => void;
  setData: (d: T | null) => void;
}

export function useAsync<T>(fn: () => Promise<T>, deps: ReadonlyArray<unknown>, enabled = true): AsyncState<T> {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [loading, setLoading] = useState<boolean>(enabled);
  const [tick, setTick] = useState(0);
  const fnRef = useRef(fn);
  fnRef.current = fn;

  useEffect(() => {
    if (!enabled) {
      setLoading(false);
      return;
    }
    let cancelled = false;
    setLoading(true);
    fnRef
      .current()
      .then((d) => {
        if (cancelled) return;
        setData(d);
        setError(null);
      })
      .catch((e: unknown) => {
        if (!cancelled) setError(toApiError(e));
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, tick, enabled]);

  const reload = useCallback(() => setTick((t) => t + 1), []);
  return { data, error, loading, reload, setData };
}

// ---------- perfis com polling (5 s com execução ativa, senão 30 s) ----------

export interface ProfilesState {
  profiles: Profile[] | null;
  error: ApiError | null;
  loading: boolean;
  refresh: () => Promise<void>;
}

export const ProfilesContext = createContext<ProfilesState | null>(null);

export function useProfiles(): ProfilesState {
  const c = useContext(ProfilesContext);
  if (!c) throw new Error('ProfilesContext ausente');
  return c;
}

export function isRunActive(p: Profile): boolean {
  const s = p.lastRun?.status;
  return s === 'pending' || s === 'running';
}

export function useProfilesPolling(api: Api): ProfilesState {
  const [profiles, setProfiles] = useState<Profile[] | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [loading, setLoading] = useState(true);

  const refresh = useCallback(async () => {
    try {
      const list = await api.listProfiles();
      setProfiles(list);
      setError(null);
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setLoading(false);
    }
  }, [api]);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  const busy = profiles?.some(isRunActive) ?? false;
  useEffect(() => {
    const id = window.setInterval(() => void refresh(), busy ? 5000 : 30000);
    return () => window.clearInterval(id);
  }, [refresh, busy]);

  return useMemo(() => ({ profiles, error, loading, refresh }), [profiles, error, loading, refresh]);
}
