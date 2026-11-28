// Tipos do contrato da API local (docs/api-contract.md). JSON camelCase, datas ISO-8601 UTC, moeda BRL.
// `null` em valores monetários significa DESCONHECIDO (nunca 0).

export type Kind = 'known' | 'estimated' | 'unknown';

export type ProviderId = 'codex-cli' | 'claude-cli' | 'openai-api' | 'anthropic-api';
export type SettingsProvider = 'none' | ProviderId;
export type ProfileProvider = 'inherit' | ProviderId;
export type AnalysisProvider = ProviderId | 'none';

export type Condition = 'any' | 'new' | 'used';
export type RunStatus = 'pending' | 'running' | 'succeeded' | 'partial' | 'failed' | 'interrupted';
/** `partial`: a fonte respondeu, mas parte das páginas dos anúncios não pôde ser lida (bloqueio, remoção, limite). */
export type SourceRunStatus = 'ok' | 'partial' | 'unavailable' | 'skipped' | 'error';
export type ListingState = 'new' | 'favorite' | 'discarded' | 'purchased';
/** `irrelevant`: resultados indexados que a Central ocultou da visão principal (outro tipo de item ou região muito fora do raio). */
export type ListingFilter = ListingState | 'all' | 'irrelevant';
export type ListingSort = 'rank' | 'price' | 'recent';
export type Confidence = 'low' | 'medium' | 'high';
export type RequirementStatus = 'met' | 'unmet' | 'unknown';
export type TravelMethod = 'route' | 'straight-line' | 'unknown';
export type RefCondition = 'new' | 'used' | 'unknown';
export type Feasibility = 'viable' | 'limited' | 'unavailable';
export type SecretName = 'openai' | 'anthropic' | 'search';

export interface Origin {
  label: string;
  lat: number;
  lon: number;
}

export interface ProfileParams {
  keywords: string[];
  minPrice: number | null;
  maxPrice: number | null;
  location: string | null;
  radiusKm: number | null;
  mustHave: string[];
  niceToHave: string[];
  condition: Condition;
}

export interface SourceStatus {
  source: string;
  status: SourceRunStatus;
  message: string;
}

export interface Run {
  id: number;
  status: RunStatus;
  startedAt: string;
  finishedAt: string | null;
  summary: string | null;
  sourceStatus: SourceStatus[];
}

export interface ProfileCounts {
  total: number;
  new: number;
  favorite: number;
  discarded: number;
  purchased: number;
  /** Ocultados automaticamente por irrelevância; não entram nos demais totais. */
  irrelevant?: number;
}

export interface ProfileAi {
  provider: ProfileProvider;
  model: string | null;
}

export interface Profile {
  id: number;
  name: string;
  description: string;
  params: ProfileParams;
  budgetTotal: number | null;
  sources: string[];
  frequencyMinutes: number;
  paused: boolean;
  ai: ProfileAi;
  origin: Origin | null;
  lastRunAt: string | null;
  nextRunAt: string | null;
  lastRun: Run | null;
  counts: ProfileCounts;
}

/** Corpo de POST/PUT /api/profiles: Profile sem id e sem campos calculados. */
export type ProfileInput = Omit<Profile, 'id' | 'lastRunAt' | 'nextRunAt' | 'lastRun' | 'counts'>;

export interface PricePoint {
  at: string;
  price: number | null;
}

export interface Requirement {
  text: string;
  status: RequirementStatus;
  note: string | null;
}

export interface CostLine {
  value: number | null;
  kind: Kind;
}

export interface UpgradeItem {
  name: string;
  value: number | null;
  kind: Kind;
  note: string | null;
}

export interface UpgradesCost extends CostLine {
  items: UpgradeItem[];
}

export interface TravelCost extends CostLine {
  distanceKm: number | null;
  durationMin: number | null;
  method: TravelMethod;
  tollsKnown: boolean;
  note: string | null;
}

export interface TotalCost extends CostLine {
  unknownParts: string[];
}

export interface BudgetInfo {
  limit: number;
  remaining: number;
  excess: number;
}

export interface Costs {
  listing: CostLine;
  upgrades: UpgradesCost;
  travel: TravelCost;
  total: TotalCost;
  budget: BudgetInfo | null;
}

export interface Reference {
  title: string;
  url: string;
  price: number | null;
  condition: RefCondition;
  retrievedAt: string;
  source: string;
  attributes: string | null;
}

export interface ComparablePrice {
  median: number | null;
  count: number;
  deltaPct: number | null;
}

export interface ScoreComponent {
  key: string;
  label: string;
  points: number;
  max: number;
  note: string;
  /** false = sem dados para este componente (pontuação neutra, não é mérito nem demérito). */
  hasData?: boolean;
}

export interface Analysis {
  id: number;
  version: number;
  createdAt: string;
  provider: AnalysisProvider;
  model: string | null;
  score: number | null;
  confidence: Confidence;
  rank: number | null;
  summary: string;
  requirements: Requirement[];
  costs: Costs;
  references: Reference[];
  comparablePrice: ComparablePrice | null;
  suggestedMaxPrice?: number | null;
  uncertainties: string[];
  /** Motivo quando o preço anunciado parece simbólico/fictício/fora do normal. Suspeita, nunca certeza; null/ausente = sem suspeita. */
  priceSuspicion?: string | null;
  components: ScoreComponent[];
  warnings: string[];
}

export interface Listing {
  id: number;
  profileId: number;
  source: string;
  sourceId: string;
  url: string | null;
  title: string;
  price: number | null;
  currency: string;
  location: string | null;
  description: string | null;
  imageUrls: string[];
  collectedAt: string;
  firstSeenAt: string;
  lastSeenAt: string;
  state: ListingState;
  /** Resultado de busca indexada: preço, local e descrição vêm da web e devem ser confirmados no anúncio original. */
  indexed?: boolean;
  /** Preenchido quando a Central ocultou o resultado por ser claramente irrelevante (motivo). */
  irrelevantReason?: string | null;
  priceHistory: PricePoint[];
  /** Sempre a análise da versão mais recente do anúncio; nunca uma análise de versão anterior. */
  analysis: Analysis | null;
  /** Há análise antiga (os dados do anúncio mudaram depois): não é exibida nem ranqueada até reanalisar. */
  analysisOutdated?: boolean;
}

export interface ImportInput {
  url: string | null;
  title: string;
  price: number | null;
  location: string | null;
  description: string | null;
  source: 'olx' | 'facebook-marketplace' | 'manual';
}

export interface Health {
  status: 'ok';
  version: string;
  dataDir: string;
  startedAt: string;
}

export interface Settings {
  ai: { provider: SettingsProvider; model: string | null };
  travel: { origin: Origin | null; consumptionKmPerL: number; fuelPricePerL: number; roundTrip: boolean };
  search: { provider: 'none' | 'tavily' };
  secrets: Record<SecretName, boolean>;
  schedulerEnabled: boolean;
}

/** PUT /api/settings não aceita segredos. */
export type SettingsInput = Omit<Settings, 'secrets'>;

export interface AiProviderInfo {
  id: ProviderId;
  label: string;
  available: boolean;
  detail: string;
  models: string[];
  cost: string;
}

export interface GeocodeResult {
  label: string;
  lat: number;
  lon: number;
}

export interface SourceInfo {
  id: string;
  label: string;
  feasibility: Feasibility;
  mode: string;
  note: string;
  searchUrlTemplate: string | null;
}

export interface SearchLink {
  source: string;
  label: string;
  url: string;
}

export interface RunResponse {
  run: Run;
  alreadyActive?: boolean;
}
