import type {
  AiProviderInfo,
  Analysis,
  GeocodeResult,
  Health,
  ImportInput,
  Listing,
  ListingFilter,
  ListingSort,
  ListingState,
  Profile,
  ProfileInput,
  ProviderId,
  Run,
  RunResponse,
  SearchLink,
  SecretName,
  Settings,
  SettingsInput,
  SourceInfo,
} from './types';

/** Erro padronizado: vem de { error: { code, message } } da API, ou de falha de rede/parse. */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string;

  constructor(status: number, code: string, message: string) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
  }
}

export const NETWORK_MESSAGE =
  'Não foi possível falar com o serviço local. Verifique se a Central de Oportunidades está em execução.';

export interface Api {
  health(): Promise<Health>;
  listProfiles(): Promise<Profile[]>;
  getProfile(id: number): Promise<Profile>;
  createProfile(body: ProfileInput): Promise<Profile>;
  updateProfile(id: number, body: ProfileInput): Promise<Profile>;
  deleteProfile(id: number): Promise<void>;
  runProfile(id: number): Promise<RunResponse>;
  pauseProfile(id: number): Promise<Profile>;
  resumeProfile(id: number): Promise<Profile>;
  listRuns(id: number): Promise<Run[]>;
  listListings(id: number, state: ListingFilter, sort: ListingSort): Promise<Listing[]>;
  setListingState(id: number, listingId: number, state: ListingState): Promise<Listing>;
  reanalyze(id: number, listingId: number): Promise<Listing>;
  listAnalyses(id: number, listingId: number): Promise<Analysis[]>;
  importListing(id: number, body: ImportInput): Promise<Listing>;
  getSettings(): Promise<Settings>;
  putSettings(body: SettingsInput): Promise<Settings>;
  putSecret(name: SecretName, value: string | null): Promise<{ secrets: Settings['secrets'] }>;
  listProviders(): Promise<AiProviderInfo[]>;
  listModels(provider: ProviderId): Promise<{ models: string[] }>;
  geocode(query: string): Promise<{ results: GeocodeResult[] }>;
  listSources(): Promise<SourceInfo[]>;
  searchLinks(id: number): Promise<{ links: SearchLink[] }>;
  backup(): Promise<{ path: string }>;
}

type Method = 'GET' | 'POST' | 'PUT' | 'DELETE';

export function createApi(fetchImpl?: typeof fetch): Api {
  const f: typeof fetch = fetchImpl ?? ((input, init) => fetch(input, init));

  async function request<T>(method: Method, path: string, body?: unknown): Promise<T> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    // Toda requisição que muda estado leva X-Central (força preflight CORS, que o servidor nega).
    if (method !== 'GET') headers['X-Central'] = '1';
    let payload: string | undefined;
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      payload = JSON.stringify(body);
    }

    let res: Response;
    try {
      res = await f(path, { method, headers, body: payload });
    } catch {
      throw new ApiError(0, 'network', NETWORK_MESSAGE);
    }

    if (res.status === 204) return undefined as T;

    let data: unknown = null;
    const text = await res.text();
    if (text) {
      try {
        data = JSON.parse(text);
      } catch {
        if (res.ok) throw new ApiError(res.status, 'bad_response', 'Resposta inválida do serviço local.');
      }
    }

    if (!res.ok) {
      const err = (data as { error?: { code?: string; message?: string } } | null)?.error;
      throw new ApiError(
        res.status,
        err?.code ?? `http_${res.status}`,
        err?.message ?? `A requisição falhou (HTTP ${res.status}).`,
      );
    }
    return data as T;
  }

  const p = (id: number) => `/api/profiles/${encodeURIComponent(String(id))}`;

  return {
    health: () => request('GET', '/api/health'),
    listProfiles: () => request('GET', '/api/profiles'),
    getProfile: (id) => request('GET', p(id)),
    createProfile: (body) => request('POST', '/api/profiles', body),
    updateProfile: (id, body) => request('PUT', p(id), body),
    deleteProfile: (id) => request('DELETE', p(id)),
    runProfile: (id) => request('POST', `${p(id)}/run`),
    pauseProfile: (id) => request('POST', `${p(id)}/pause`),
    resumeProfile: (id) => request('POST', `${p(id)}/resume`),
    listRuns: (id) => request('GET', `${p(id)}/runs`),
    listListings: (id, state, sort) => {
      const q = new URLSearchParams();
      // Sem `state`, a API devolve todos exceto descartados.
      if (state !== 'all') q.set('state', state);
      q.set('sort', sort);
      return request('GET', `${p(id)}/listings?${q.toString()}`);
    },
    setListingState: (id, listingId, state) =>
      request('PUT', `${p(id)}/listings/${encodeURIComponent(String(listingId))}/state`, { state }),
    reanalyze: (id, listingId) =>
      request('POST', `${p(id)}/listings/${encodeURIComponent(String(listingId))}/reanalyze`),
    listAnalyses: (id, listingId) =>
      request('GET', `${p(id)}/listings/${encodeURIComponent(String(listingId))}/analyses`),
    importListing: (id, body) => request('POST', `${p(id)}/import`, body),
    getSettings: () => request('GET', '/api/settings'),
    putSettings: (body) => request('PUT', '/api/settings', body),
    putSecret: (name, value) => request('PUT', '/api/settings/secrets', { name, value }),
    listProviders: () => request('GET', '/api/ai/providers'),
    listModels: (provider) => request('GET', `/api/ai/models?provider=${encodeURIComponent(provider)}`),
    geocode: (query) => request('POST', '/api/geocode', { query }),
    listSources: () => request('GET', '/api/sources'),
    searchLinks: (id) => request('POST', `${p(id)}/search-links`),
    backup: () => request('POST', '/api/maintenance/backup'),
  };
}

export function toApiError(e: unknown): ApiError {
  if (e instanceof ApiError) return e;
  return new ApiError(0, 'unknown', e instanceof Error ? e.message : 'Erro inesperado.');
}
