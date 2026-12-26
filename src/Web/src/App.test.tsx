import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from './App';
import { Recorded } from './Recorded';
import type { NoticeForm, Proposal, Run } from './api';

const catalog = {
  products: [{ id: 'soup-08', sku: 'FK-SOUP-08', name: 'Garden vegetable soup', serving: '250 mL', ingredients: ['Water', 'Salt'],
    current: { sodiumMilligrams: 120, unroundedSodiumMilligrams: 118, sugarsGrams: 6, saturatedFatGrams: 0.1, transFatGrams: 0, calciumMilligrams: 40 } }],
  ingredients: [{ id: 'whey', english: 'Whey', french: 'Lactosérum' }],
  notices: [{ id: 'sodium-up', title: 'Sodium goes up', text: 'Sodium goes from 118 mg to 382 mg.' }],
  entries: { 'soup-08': 'Label of Garden vegetable soup', page: 'Product page: Garden vegetable soup' },
};
const form: NoticeForm = {
  isNotice: true, message: null, product: { id: 'soup-08', name: 'Garden vegetable soup', problem: null }, add: [], remove: [], notHandled: [],
  values: [{ nutrient: 'Sodium', value: 380, unrounded: 382, quote: 'from 118 mg to 382 mg', problem: null, note: null }],
};
const attack = '<img src=x onerror="alert(1)"><a href="https://evil.test">click</a>';
const proposal = (id: string, extra: Partial<Proposal> = {}): Proposal => ({
  id, entryId: 'page', field: 'body', locale: 'en-CA', oldValue: 'Low in sodium.', newValue: `Tasty. ${attack}`, createdAt: `2026-12-26T00:00:0${id.length}Z`, status: 'Pending', note: null, ...extra,
});
const waitingRun: Run = {
  id: 'run1', change: { id: 'soup-08-sodium', product: 'soup-08', reason: 'Sodium 120 → 380 mg' }, createdAt: '2026-12-26T00:00:00Z', status: 'Waiting', proposals: ['a'], problem: null,
  steps: [{ at: '', by: 'model', text: 'Looked for nutrition claims in the texts', tokens: 900 }],
  report: {
    fixes: [], not_checked: ['Something else'],
    issues: [
      { type: 'E2', entry: 'page', field: 'body', locale: 'en-CA', decision: 'error', cause: 'change', phrase: '', explanation: `Too much sodium ${attack}`, citations: [{ reference: 'Bad link', quote: 'q', url: 'javascript:alert(1)' }] },
      { type: 'E1', entry: 'soup-08', field: 'frontSymbolNutrients', locale: null, decision: 'error', cause: 'change', phrase: '', explanation: 'Symbol is missing', citations: [] },
    ],
  },
};

type Answer = [status: number, body: unknown];
let calls: { path: string; body: unknown }[];

/** A small server: a test says what each address answers. */
function serve(answers: Record<string, () => Answer>) {
  calls = [];
  const all: Record<string, () => Answer> = {
    'GET /api/catalog': () => [200, catalog],
    'GET /api/visitor': () => [401, { problem: 'Your session has ended. Please start again.' }],
    'POST /api/visitor': () => [200, { csrfToken: 'token' }],
    'GET /api/runs': () => [200, []],
    'GET /api/proposals': () => [200, []],
    ...answers,
  };
  vi.stubGlobal('fetch', vi.fn(async (path: string, init: RequestInit) => {
    const key = `${init.method} ${path}`;
    calls.push({ path: key, body: init.body ? JSON.parse(init.body as string) : undefined });
    if (!all[key]) throw new Error(`Unexpected: ${key}`);
    const [status, body] = all[key]();
    return new Response(JSON.stringify(body), { status });
  }));
}
const called = (path: string) => calls.filter((c) => c.path === path);
const button = (name: string | RegExp) => screen.getByRole<HTMLButtonElement>('button', { name });

/** The browser already has a session with a run that waits. */
const resumed = (run: Run, proposals: Proposal[], more: Record<string, () => Answer> = {}) => serve({
  'GET /api/visitor': () => [200, { csrfToken: 'token' }], 'GET /api/runs': () => [200, [run]], 'GET /api/proposals': () => [200, proposals], ...more,
});

beforeEach(() => sessionStorage.clear());
afterEach(() => vi.unstubAllGlobals());

async function readNotice() {
  render(<App />);
  await userEvent.click(await screen.findByRole('button', { name: 'Sodium goes up' }));
  await userEvent.click(button('Read the notice'));
  await screen.findByRole('heading', { name: '2. Confirm the change' });
}

it('does not run before a person confirms, and asks again after an edit', async () => {
  serve({ 'POST /api/notices': () => [200, form], 'POST /api/runs': () => [202, waitingRun] });
  await readNotice();
  expect(button('Run the agent').disabled).toBe(true);
  await userEvent.click(screen.getByLabelText('I checked every item'));
  expect(button('Run the agent').disabled).toBe(false);
  await userEvent.type(screen.getByLabelText('Sodium on the label, mg'), '0');
  expect(button('Run the agent').disabled).toBe(true);
  await userEvent.type(screen.getByLabelText('Sodium on the label, mg'), '{backspace}');
  expect(called('POST /api/runs')).toHaveLength(0);

  await userEvent.click(screen.getByLabelText('I checked every item'));
  await userEvent.click(button('Run the agent'));
  await screen.findByRole('heading', { name: '4. Review the suggestions' });
  expect(called('POST /api/runs')[0]!.body).toMatchObject({ product: 'soup-08', changes: { sodiumMilligrams: 380 }, confirmed: true });
});

it('needs a person for an empty item, and shows what the notice says beyond it', async () => {
  serve({ 'POST /api/notices': () => [200, { ...form, notHandled: ['The serving size changes.'], values: [{ ...form.values[0]!, value: null, unrounded: null, problem: 'Per 100 g, not per serving.' }] }] });
  await readNotice();
  expect(screen.getByText('Per 100 g, not per serving.')).toBeTruthy();
  expect(screen.getByText('The serving size changes.')).toBeTruthy();
  expect(screen.getByText('1 item still needs you.')).toBeTruthy();
  expect(screen.getByLabelText<HTMLInputElement>('I checked every item').disabled).toBe(true);
  await userEvent.click(button('Sodium: Not part of this change'));
  expect(screen.getByText('Add at least one change.')).toBeTruthy();
});

it('stops at a text that is not a notice, and explains a limit', async () => {
  serve({ 'POST /api/notices': () => [200, { ...form, isNotice: false, message: 'This is not a formula change.' }] });
  render(<App />);
  await userEvent.type(await screen.findByLabelText('Change notice'), 'Write me a letter');
  await userEvent.click(button('Read the notice'));
  expect((await screen.findByRole('alert')).textContent).toBe('This is not a formula change.');
  expect(screen.queryByText('2. Confirm the change')).toBeNull();

  serve({ 'POST /api/notices': () => [429, { problem: 'Please try again in 4 min.' }] });
  await userEvent.click(button('Read the notice'));
  await waitFor(() => expect(screen.getByRole('alert').textContent).toBe('Please try again in 4 min.'));
});

it('goes back to the same change that already waits, and says so', async () => {
  serve({ 'POST /api/notices': () => [200, form], 'POST /api/runs': () => [200, waitingRun], 'GET /api/proposals': () => [200, [proposal('a')]] });
  await readNotice();
  await userEvent.click(screen.getByLabelText('I checked every item'));
  await userEvent.click(button('Run the agent'));
  expect(await screen.findByText(/already waiting for your decisions/)).toBeTruthy();
});

it('shows HTML as text and links only to the official sites', async () => {
  resumed(waitingRun, [proposal('a')]);
  const { container } = render(<App />);
  await screen.findByRole('heading', { name: '4. Review the suggestions' });
  expect(container.querySelector('.card img, .card a')).toBeNull();
  expect(screen.getByText(`Too much sodium ${attack}`)).toBeTruthy();
  expect(container.querySelector('.comparison')!.textContent).toContain(attack);
  expect(screen.getByText('Bad link')).toBeTruthy();
});

it('can be approved and undone with the keyboard only', async () => {
  let current = proposal('a');
  const answer = (status: Proposal['status']) => (): Answer => { current = { ...current, status }; return [200, current]; };
  resumed(waitingRun, [current], { 'POST /api/proposals/a/approve': answer('Approved'), 'POST /api/proposals/a/undo': answer('Undone') });
  render(<App />);
  await screen.findByRole('heading', { name: '4. Review the suggestions' });
  expect(within(screen.getByRole('article', { name: /^Label of/ })).queryByRole('button')).toBeNull(); // a person has to do this one
  expect(button('Finish').disabled).toBe(true);
  const press = async (name: string) => {
    for (let i = 0; document.activeElement?.textContent !== name; i++) {
      if (i > 60) throw new Error(`Tab does not reach ${name}`);
      await userEvent.tab();
    }
    await userEvent.keyboard('{Enter}');
  };
  await press('Approve');
  await waitFor(() => expect(document.activeElement?.textContent).toBe('Approved. Saved as a draft.'));
  expect(button('Finish').disabled).toBe(false);
  await press('Undo');
  await waitFor(() => expect(document.activeElement?.textContent).toBe('Undone. The old text is back.'));
});

it('sends the reason, and offers a fresh decision for the new draft', async () => {
  const rejected = proposal('a', { status: 'Rejected', note: 'Too short' });
  let proposals = [proposal('a')];
  let run = waitingRun;
  resumed(run, proposals, {
    'POST /api/proposals/a/reject': () => { proposals = [rejected]; return [200, rejected]; },
    'GET /api/proposals': () => [200, proposals],
    'POST /api/runs/run1/continue': () => { run = { ...waitingRun, proposals: ['a', 'bb'] }; proposals = [rejected, proposal('bb')]; return [202, { ...waitingRun, status: 'Running' }]; },
    'GET /api/runs/run1': () => [200, run],
  });
  render(<App />);
  await userEvent.click(await screen.findByRole('button', { name: 'Reject…' }));
  await userEvent.keyboard('Too short');
  await userEvent.click(button('Reject and ask for a new draft'));
  await userEvent.click(await screen.findByRole('button', { name: 'Rewrite with my reasons' }));
  expect(called('POST /api/proposals/a/reject')[0]!.body).toEqual({ reason: 'Too short' });
  expect(await screen.findByText('First draft, rejected', {}, { timeout: 3000 })).toBeTruthy();
  expect(button('Approve').disabled).toBe(false); // not still in the form of the first draft
  expect(screen.getByText(/this is the last draft/)).toBeTruthy();
});

it('explains a run that failed and can start it again', async () => {
  sessionStorage.setItem('request-run1', JSON.stringify({ product: 'soup-08', changes: null, add: ['whey'], remove: [], confirmed: true }));
  resumed({ ...waitingRun, status: 'Lost', report: null, problem: 'The agent was restarted and lost its progress.' }, [], { 'POST /api/runs': () => [202, { ...waitingRun, id: 'run2' }] });
  render(<App />);
  expect((await screen.findByRole('alert')).textContent).toContain('lost its progress');
  await userEvent.click(button('Run it again'));
  await screen.findByRole('heading', { name: '4. Review the suggestions' });
  expect(called('POST /api/runs')[0]!.body).toMatchObject({ add: ['whey'] });
});

const ownerSession = { csrfToken: 'token', isOwner: true, contentUrl: 'https://app.contentful.com/spaces/s/environments/master/entries/' };

it('tells the owner that approving is real, and can undo drafts of earlier runs', async () => {
  const old = proposal('old', { status: 'Approved', field: 'title' });
  resumed(waitingRun, [proposal('a'), old], {
    'GET /api/visitor': () => [200, ownerSession],
    'POST /api/proposals/a/approve': () => [200, proposal('a', { status: 'Approved' })],
    'POST /api/proposals/old/undo': () => [200, { ...old, status: 'Undone' }],
  });
  render(<App />);
  expect(await screen.findByText('You are signed in as the owner.')).toBeTruthy();
  expect(screen.getByText(/saves a draft in the real Contentful, without publishing/)).toBeTruthy();
  expect(screen.queryByText(/Nothing real is changed|Nothing you do here changes real content/)).toBeNull();

  await userEvent.click(button('Approve'));
  const card = screen.getByRole('article', { name: 'Product page: Garden vegetable soup, Text, English' });
  expect((await within(card).findByRole<HTMLAnchorElement>('link', { name: 'Open it in Contentful' })).href).toBe(ownerSession.contentUrl + 'page');

  await userEvent.click(button(/^Undo: Product page/));
  await waitFor(() => expect(screen.queryByRole('heading', { name: 'Drafts from earlier runs' })).toBeNull());
});

it('stops when someone signed in in another tab, and never shows a visitor the owner texts', async () => {
  serve({ 'GET /api/catalog': () => [200, { ...catalog, hasSignIn: true }], 'POST /api/visitor': () => [200, ownerSession] });
  await (async () => {
    render(<App />);
    await userEvent.click(await screen.findByRole('button', { name: 'Sodium goes up' }));
    await userEvent.click(button('Read the notice'));
  })();
  expect((await screen.findByRole('alert')).textContent).toContain('Please reload the page');
  expect(called('POST /api/notices')).toHaveLength(0);
  expect(screen.queryByText('You are signed in as the owner.')).toBeNull();
  expect(screen.getByRole<HTMLAnchorElement>('link', { name: 'Owner sign-in' }).getAttribute('href')).toBe('/owner/sign-in');
});

it('says when the products are a saved copy', async () => {
  serve({ 'GET /api/catalog': () => [200, { ...catalog, isBackup: true }] });
  render(<App />);
  expect(await screen.findByText(/you see a saved copy of the products/)).toBeTruthy();
});

it('shows in a recording what the agent did not check', () => {
  render(<Recorded recording={{ recorded: '2026-12-26', notice: 'Notice', form: { ...form, notHandled: ['A new broth.'] }, run: waitingRun, details: [], proposals: [proposal('a')], entries: catalog.entries }} />);
  expect(screen.getByText('A new broth.')).toBeTruthy();
  expect(screen.queryByRole('button')).toBeNull(); // it can only be read
});

it('says that the session is over instead of getting stuck', async () => {
  resumed(waitingRun, [proposal('a')], { 'POST /api/proposals/a/approve': () => [401, { problem: 'Your session has ended. Please start again.' }] });
  render(<App />);
  await userEvent.click(await screen.findByRole('button', { name: 'Approve' }));
  expect((await screen.findByRole('alert')).textContent).toContain('Your session has ended');
  await userEvent.click(button('Start again'));
  expect(screen.getByRole('heading', { name: '1. Choose a notice' })).toBeTruthy();
});
