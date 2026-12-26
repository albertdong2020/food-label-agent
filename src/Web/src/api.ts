// The shapes that the server sends, and the calls the page makes. See Runs/, Notices/, Proposals/ and Pages/ in src/FoodLabel.McpServer.

export type Nutrient = 'SaturatedFat' | 'TransFat' | 'Sugars' | 'Sodium' | 'Calcium';
export type Amounts = Partial<Record<
  'saturatedFatGrams' | 'transFatGrams' | 'sugarsGrams' | 'sodiumMilligrams' | 'unroundedSodiumMilligrams' | 'calciumMilligrams', number | null>>;

export type Category = 'Soup' | 'Cereal' | 'SnackBar' | 'Yogurt' | 'FrozenEntree';
export interface Product { id: string; sku: string; name: string; category: Category; serving: string; current: Amounts; ingredients: string[] | null }
export interface Ingredient { id: string; english: string; french: string }
export interface SampleNotice { id: string; title: string; text: string }
export interface Catalog { products: Product[]; ingredients: Ingredient[]; notices: SampleNotice[]; entries: Record<string, string>; isBackup?: boolean; hasSignIn?: boolean }
/** `contentUrl` is only there for the owner, who writes to the real Contentful. Add an entry id to it. */
export interface Session { csrfToken: string; isOwner: boolean; contentUrl: string | null }

export type Locale = 'en-CA' | 'fr-CA';
export type Localized<T> = Record<Locale, T>;
export interface ProductDetails {
  id: string; sku: string; category: Category; name: Localized<string>; ingredients: Localized<string>; allergenStatement: Localized<string>;
  servingSizeValue: number; servingSizeUnit: string; saturatedFatGrams: number; transFatGrams: number; sugarsGrams: number; sodiumMilligrams: number; calciumMilligrams: number;
  frontSymbolNutrients: ('SaturatedFat' | 'Sugars' | 'Sodium')[]; frontClaims: Localized<string[]>;
}
export interface ProductContent {
  product: ProductDetails;
  pages: { id: string; pageType: 'Product' | 'Recipe'; title: Localized<string>; body: Localized<string> }[];
  promos: { id: string; channel: string; headline: Localized<string>; body: Localized<string> }[];
}
/** `yours` has the drafts that this visitor approved. It is null if there are none for this product. */
export interface ProductView { published: ProductContent; yours: ProductContent | null; isBackup: boolean }

export interface NoticeValue { nutrient: Nutrient; value: number | null; unrounded: number | null; quote: string; problem: string | null; note: string | null }
export interface NoticeIngredient { id: string | null; english: string | null; french: string | null; quote: string; problem: string | null }
export interface NoticeForm {
  isNotice: boolean;
  message: string | null;
  product: { id: string | null; name: string | null; problem: string | null } | null;
  values: NoticeValue[];
  add: NoticeIngredient[];
  remove: NoticeIngredient[];
  notHandled: string[];
}

export interface RunRequest { product: string; changes: Amounts | null; add: string[]; remove: string[]; confirmed: boolean }
export type RunStatus = 'Running' | 'Waiting' | 'Finished' | 'Failed' | 'Lost';
export interface Step { at: string; by: string; text: string; tokens: number | null }
export interface StepDetail { input?: unknown; output?: unknown }
export interface Citation { reference: string; quote: string; url: string }
export interface Issue {
  type: string;
  entry: string;
  field: string | null;
  locale: string | null;
  decision: 'error' | 'needs_human';
  explanation: string;
  phrase: string;
  citations: Citation[];
  cause: 'change' | 'existing';
  suggestion?: string;
}
export interface Fix { entry: string; field: string; locale: string; new: string | null; problem: string; suggested_rule?: { text: string } }
export interface Report { issues: Issue[]; fixes: Fix[]; not_checked: string[]; sources?: Record<string, string> }
export interface Run {
  id: string;
  change: { id: string; product: string; reason: string };
  createdAt: string;
  status: RunStatus;
  steps: Step[];
  proposals: string[];
  report: Report | null;
  problem: string | null;
}

export type ProposalStatus = 'Pending' | 'Applying' | 'Approved' | 'Rejected' | 'Outdated' | 'Undoing' | 'Undone';
export interface Proposal {
  id: string;
  entryId: string;
  field: string;
  locale: string;
  oldValue: string;
  newValue: string;
  createdAt: string;
  status: ProposalStatus;
  note: string | null;
}

/** A refusal or failure. The message is in plain English and can be shown as it is. */
export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly body?: unknown) { super(message); }
  get sessionEnded() { return this.status === 401; }
}

let csrfToken = '';
let isOwner = false; // as the page shows it

async function send(method: 'GET' | 'POST', path: string, body?: unknown): Promise<{ status: number; data: unknown }> {
  let response: Response;
  try {
    response = await fetch(path, {
      method,
      headers: { ...(method === 'POST' && { 'X-Csrf-Token': csrfToken }), ...(body !== undefined && { 'Content-Type': 'application/json' }) },
      ...(body !== undefined && { body: JSON.stringify(body) }),
    });
  } catch {
    throw new ApiError('The site cannot be reached. Please check your connection and try again.', 0);
  }
  const data: unknown = await response.json().catch(() => null);
  if (response.ok) return { status: response.status, data };
  const problem = (data as { problem?: unknown } | null)?.problem;
  throw new ApiError(typeof problem === 'string' ? problem : 'Something went wrong. Please try again.', response.status, data);
}

const get = async <T>(path: string) => (await send('GET', path)).data as T;
const post = async <T>(path: string, body?: unknown) => (await send('POST', path, body)).data as T;

export const getCatalog = () => get<Catalog>('/api/catalog');
export const getProduct = (id: string) => get<ProductView>(`/api/products/${encodeURIComponent(id)}`);

/** Starts a session, or goes on with the one this browser already has. */
async function startSession() {
  const session = await post<Session>('/api/visitor');
  // Signed in or out in another tab: this page would say the wrong thing about where approved texts go.
  if (!!session.isOwner !== isOwner) throw new ApiError('You signed in or out in the meantime. Please reload the page.', 409);
  csrfToken = session.csrfToken;
}

/** Null if this browser has no session, so there is nothing to go back to. */
export async function resumeSession(): Promise<Session | null> {
  isOwner = false;
  try {
    const session = await get<Session>('/api/visitor');
    csrfToken = session.csrfToken;
    isOwner = !!session.isOwner;
    return session;
  } catch (error) {
    if (error instanceof ApiError && error.sessionEnded) return null;
    throw error;
  }
}

export async function readNotice(text: string) {
  await startSession();
  return post<NoticeForm>('/api/notices', { text });
}

/** `isNew` is false if the same change was already running or waiting: the answer is that run. */
export async function startRun(request: RunRequest) {
  await startSession();
  const { status, data } = await send('POST', '/api/runs', request);
  return { run: data as Run, isNew: status === 202 };
}

/** The server forgets the owner when the session ends. What follows is a visitor. */
export const forgetOwner = () => { isOwner = false; };
export const signOut = () => post<null>('/api/owner/sign-out');

export const getRuns = () => get<Run[]>('/api/runs');
export const getRun = (id: string) => get<Run>(`/api/runs/${id}`);
export const getStep = (id: string, index: number) => get<StepDetail>(`/api/runs/${id}/steps/${index}`);
export const continueRun = (id: string) => post<Run>(`/api/runs/${id}/continue`);
export const getProposals = () => get<Proposal[]>('/api/proposals');
export const approve = (id: string) => post<Proposal>(`/api/proposals/${id}/approve`);
export const undo = (id: string) => post<Proposal>(`/api/proposals/${id}/undo`);
export const reject = (id: string, reason: string) => post<Proposal>(`/api/proposals/${id}/reject`, { reason: reason || null });
