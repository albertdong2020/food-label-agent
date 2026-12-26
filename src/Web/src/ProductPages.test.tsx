import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ProductContent } from './api';
import { ProductList, ProductPage } from './ProductPages';

const attack = '<img src=x onerror="alert(1)">';
const content = (body: string, claims: string[]): ProductContent => ({
  product: {
    id: 'soup-08', sku: 'FK-SOUP-08', category: 'Soup', name: { 'en-CA': 'Garden soup', 'fr-CA': 'Soupe du jardin' }, ingredients: { 'en-CA': 'Water, Salt', 'fr-CA': 'Eau, Sel' },
    allergenStatement: { 'en-CA': '', 'fr-CA': '' }, servingSizeValue: 250, servingSizeUnit: 'mL', saturatedFatGrams: 0.1, transFatGrams: 0, sugarsGrams: 6, sodiumMilligrams: 1120, calciumMilligrams: 40,
    frontSymbolNutrients: ['Sodium'], frontClaims: { 'en-CA': claims, 'fr-CA': [] },
  },
  pages: [{ id: 'page', pageType: 'Product', title: { 'en-CA': 'About it', 'fr-CA': 'À propos' }, body: { 'en-CA': body, 'fr-CA': 'Bon.' } }],
  promos: [{ id: 'promo', channel: 'newsletter', headline: { 'en-CA': 'New', 'fr-CA': 'Nouveau' }, body: { 'en-CA': attack, 'fr-CA': '' } }],
});
const serve = (body: unknown, status = 200) => vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify(body), { status })));
afterEach(() => vi.unstubAllGlobals());

it('shows a product in both languages, with every text as plain text', async () => {
  serve({ published: content('Low in sodium.', ['Low in sodium']), yours: null, isBackup: false });
  const { container } = render(<ProductPage id="soup-08" />);
  await screen.findByRole('heading', { name: 'Garden soup' });
  expect(screen.getByText('1,120 mg')).toBeTruthy();
  expect(screen.getByText('0.1 g')).toBeTruthy();
  expect(screen.getByText('High in / Élevé en')).toBeTruthy();
  expect(screen.getByText(attack)).toBeTruthy();
  expect(container.querySelector('img')).toBeNull();
  expect(screen.queryByRole('group', { name: 'Version' })).toBeNull();

  await userEvent.click(screen.getByRole('button', { name: 'Français' }));
  expect(screen.getByRole('heading', { name: 'Soupe du jardin' })).toBeTruthy();
  expect(screen.getByRole('heading', { name: 'Valeur nutritive' })).toBeTruthy();
  expect(screen.getByRole('article').lang).toBe('fr-CA');
});

it('shows the approved drafts first and can go back to the published text', async () => {
  serve({ published: content('Low in sodium.', ['Low in sodium']), yours: content('Full of taste.', []), isBackup: false });
  render(<ProductPage id="soup-08" />);
  const version = await screen.findByRole('group', { name: 'Version' });
  expect(document.querySelector('ins')?.textContent).toContain('Full');
  expect([...document.querySelectorAll('del')].map((d) => d.textContent)).toContain('Low in sodium'); // the claim on the front, crossed out
  await userEvent.click(within(version).getByRole('button', { name: 'Published' }));
  expect(screen.getByText('Low in sodium.')).toBeTruthy();
  expect(document.querySelector('ins, del')).toBeNull();
});

it('lists the products by category and explains when one does not exist', async () => {
  serve({ products: [{ id: 'soup-08', name: 'Garden soup', category: 'Soup' }, { id: 'bar-01', name: 'Oat bar', category: 'SnackBar' }], isBackup: true });
  const { unmount } = render(<ProductList />);
  expect((await screen.findByRole<HTMLAnchorElement>('link', { name: 'Oat bar' })).getAttribute('href')).toBe('/products/bar-01/');
  expect(within(screen.getByRole('region', { name: 'Soups' })).getAllByRole('link')).toHaveLength(1);
  expect(screen.getByText(/saved copy/)).toBeTruthy();
  unmount();

  serve({ problem: 'This product does not exist.' }, 404);
  render(<ProductPage id="x" />);
  expect((await screen.findByRole('alert')).textContent).toBe('This product does not exist.');
});
