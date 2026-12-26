import type { NoticeForm, Product } from './api';
import { emptyChange, fromNotice, toRequest, whyNotReady, withProduct } from './change';
import { compare } from './places';

const form: NoticeForm = {
  isNotice: true, message: null, product: { id: 'soup-08', name: 'Garden vegetable soup', problem: null },
  values: [
    { nutrient: 'Sodium', value: 380, unrounded: 382, quote: 'sodium goes to 382 mg', problem: null, note: null },
    { nutrient: 'Sugars', value: null, unrounded: null, quote: 'sugars 5 g per 100 g', problem: 'Not per serving.', note: null },
  ],
  add: [{ id: 'whey', english: 'Whey', french: 'Lactosérum', quote: 'adds whey', problem: null }],
  remove: [{ id: 'Salt', english: 'Salt', french: 'Sel', quote: 'no more salt', problem: null }],
  notHandled: [],
};

it('waits until every item is filled in or left out', () => {
  const change = fromNotice(form);
  expect(whyNotReady(change)).toBe('1 item still needs you.');
  const typed = (value: string) => ({ ...change, items: change.items.map((i) => (i.key === 'Sugars' ? { ...i, value } : i)) });
  for (const bad of ['', ' ', '-1', '1,5', 'five', '1e3']) expect(whyNotReady(typed(bad))).not.toBeNull();
  expect(whyNotReady(typed('4'))).toBeNull();
  expect(whyNotReady({ ...change, items: change.items.map((i) => ({ ...i, skipped: true })) })).toBe('Add at least one change.');
  expect(whyNotReady(emptyChange)).toBe('Choose the product first.');
});

it('sends what is shown, without what was left out', () => {
  const change = fromNotice(form);
  const request = toRequest({ ...change, confirmed: true, items: change.items.map((i) => ({ ...i, skipped: i.key === 'Sugars' })) });
  expect(request).toEqual({ product: 'soup-08', changes: { sodiumMilligrams: 380, unroundedSodiumMilligrams: 382 }, add: ['whey'], remove: ['Salt'], confirmed: true });
  expect(toRequest({ ...change, items: change.items.slice(2) }).changes).toBeNull();
});

it('asks again which ingredient goes when the product changes', () => {
  const other = { id: 'bar-07', ingredients: ['Oats'] } as Product;
  expect(whyNotReady(withProduct({ ...fromNotice({ ...form, values: [] }) }, other))).toBe('1 item still needs you.');
});

it('marks only the words that differ, and loses nothing', () => {
  const [old, next] = ['This soup is low in sodium, and herbs help.', 'This soup is tasty, and herbs help.'];
  const { before, after } = compare(old, next);
  expect(before.map((p) => p.text).join('')).toBe(old);
  expect(after.map((p) => p.text).join('')).toBe(next);
  expect(after.filter((p) => p.changed).map((p) => p.text.trim())).toEqual(['tasty']);
  expect(compare('Contient : Avoine', 'Contient : Avoine, Lait').before.every((p) => !p.changed)).toBe(true);
  expect(compare('Low in sodium', '').after).toEqual([]);
});
