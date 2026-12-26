import type { Amounts, NoticeForm, Nutrient, Product, RunRequest } from './api';

export const nutrients: Record<Nutrient, { name: string; unit: string; field: keyof Amounts }> = {
  Sodium: { name: 'Sodium', unit: 'mg', field: 'sodiumMilligrams' },
  SaturatedFat: { name: 'Saturated fat', unit: 'g', field: 'saturatedFatGrams' },
  TransFat: { name: 'Trans fat', unit: 'g', field: 'transFatGrams' },
  Sugars: { name: 'Sugars', unit: 'g', field: 'sugarsGrams' },
  Calcium: { name: 'Calcium', unit: 'mg', field: 'calciumMilligrams' },
};

/** What the notice says about one item. Items that a person added have none. */
export interface Source { quote: string; problem: string | null; note: string | null }

interface Item { key: string; source: Source | null; skipped: boolean }
/** Amounts are kept as typed. `unrounded` is only used for sodium. */
export interface ValueItem extends Item { kind: 'value'; nutrient: Nutrient; value: string; unrounded: string }
/** `id` is empty until a person has chosen. */
export interface IngredientItem extends Item { kind: 'add' | 'remove'; id: string }
export type ChangeItem = ValueItem | IngredientItem;

/** The form that a person checks before anything runs. */
export interface Change { product: string; productProblem: string | null; items: ChangeItem[]; notHandled: string[]; confirmed: boolean }

export const emptyChange: Change = { product: '', productProblem: null, items: [], notHandled: [], confirmed: false };

const text = (n: number | null) => (n === null ? '' : String(n));

export function fromNotice(form: NoticeForm): Change {
  const ingredients = (kind: 'add' | 'remove') => form[kind].map((i, n): IngredientItem => ({
    kind, key: `${kind}-${n}`, id: i.id ?? '', skipped: false, source: { quote: i.quote, problem: i.problem, note: null },
  }));
  return {
    product: form.product?.id ?? '',
    productProblem: form.product?.problem ?? null,
    items: [
      ...form.values.map((v): ValueItem => ({
        kind: 'value', key: v.nutrient, nutrient: v.nutrient, value: text(v.value), unrounded: text(v.unrounded), skipped: false,
        source: { quote: v.quote, problem: v.problem, note: v.note },
      })),
      ...ingredients('add'),
      ...ingredients('remove'),
    ],
    notHandled: form.notHandled,
    confirmed: false,
  };
}

const isAmount = (typed: string) => /^\d+(\.\d+)?$/.test(typed.trim());

export function isOpen(item: ChangeItem) {
  if (item.skipped) return false;
  if (item.kind !== 'value') return item.id === '';
  return !isAmount(item.value) || (item.nutrient === 'Sodium' && !isAmount(item.unrounded));
}

/** Why the change cannot be confirmed yet; null means that it can. */
export function whyNotReady(change: Change) {
  if (!change.product) return 'Choose the product first.';
  const open = change.items.filter(isOpen).length;
  if (open > 0) return open === 1 ? '1 item still needs you.' : `${open} items still need you.`;
  return change.items.some((i) => !i.skipped) ? null : 'Add at least one change.';
}

/** Another product has other ingredients, so what was chosen to be removed no longer counts. */
export function withProduct(change: Change, product: Product | undefined): Change {
  return {
    ...change,
    product: product?.id ?? '',
    items: change.items.map((i) => (i.kind === 'remove' && !product?.ingredients?.includes(i.id) ? { ...i, id: '' } : i)),
  };
}

export function toRequest(change: Change): RunRequest {
  const used = change.items.filter((i) => !i.skipped);
  const changes: Amounts = {};
  for (const i of used) {
    if (i.kind !== 'value') continue;
    changes[nutrients[i.nutrient].field] = Number(i.value);
    if (i.nutrient === 'Sodium') changes.unroundedSodiumMilligrams = Number(i.unrounded);
  }
  const ids = (kind: 'add' | 'remove') => used.flatMap((i) => (i.kind === kind ? [i.id] : []));
  return { product: change.product, changes: Object.keys(changes).length > 0 ? changes : null, add: ids('add'), remove: ids('remove'), confirmed: change.confirmed };
}
