import type { Catalog, Fix, Issue, Proposal, Run } from './api';

/** One text in one language: everything that was found there, and the drafts for it, oldest first. */
export interface Place { key: string; entry: string; field: string | null; locale: string | null; issues: Issue[]; drafts: Proposal[]; fix?: Fix }

const keyOf = (entry: string, field: string | null, locale: string | null) => [entry, field, locale].join('|');

/** What the change made wrong, by place. Places with a draft come first. */
export function toPlaces(run: Run, proposals: Proposal[]): Place[] {
  const places = new Map<string, Place>();
  const at = (entry: string, field: string | null, locale: string | null) => {
    const key = keyOf(entry, field, locale);
    return places.get(key) ?? places.set(key, { key, entry, field, locale, issues: [], drafts: [] }).get(key)!;
  };
  for (const issue of run.report?.issues ?? []) if (issue.cause !== 'existing') at(issue.entry, issue.field, issue.locale).issues.push(issue);
  for (const p of ofRun(run, proposals)) at(p.entryId, p.field, p.locale).drafts.push(p);
  for (const fix of run.report?.fixes ?? []) {
    const place = places.get(keyOf(fix.entry, fix.field, fix.locale));
    if (place) place.fix = fix;
  }
  const all = [...places.values()];
  return [...all.filter((p) => p.drafts.length > 0), ...all.filter((p) => p.drafts.length === 0)];
}

const ofRun = (run: Run, proposals: Proposal[]) =>
  proposals.filter((p) => run.proposals.includes(p.id)).sort((a, b) => a.createdAt.localeCompare(b.createdAt));

/** The agent rewrites each text once, and only if it was told why. */
export const willRewrite = (place: Place) => place.drafts.length === 1 && place.drafts[0]!.status === 'Rejected' && !!place.drafts[0]!.note;

const fields: Record<string, string> = {
  name: 'Name', title: 'Title', headline: 'Headline', body: 'Text', frontClaims: 'Claims on the front', allergenStatement: 'Allergen statement',
  ingredients: 'Ingredient list', frontSymbolNutrients: 'Nutrition symbol on the front',
};
const languages: Record<string, string> = { 'en-CA': 'English', 'fr-CA': 'French' };

export function placeName(place: Pick<Issue, 'entry' | 'field' | 'locale'>, entries: Catalog['entries']) {
  const details = [place.field && (fields[place.field] ?? place.field), place.locale && (languages[place.locale] ?? place.locale)];
  return { title: entries[place.entry] ?? place.entry, detail: details.filter(Boolean).join(', ') };
}

export interface Piece { text: string; changed: boolean }

export interface MergedPiece { text: string; mark: 'del' | 'ins' | null }

/** Compares two texts word by word: the pieces of each, with those that the other does not have marked as changed, and both in one text. */
export function compare(before: string, after: string): { before: Piece[]; after: Piece[]; merged: MergedPiece[] } {
  const split = (s: string) => s.match(/\s+|[\p{L}\p{N}]+|[^\s\p{L}\p{N}]/gu) ?? [];
  const [a, b] = [split(before), split(after)];
  // same[i][j]: how many pieces a[i..] and b[j..] have in common, in order
  const same = Array.from({ length: a.length + 1 }, () => new Array<number>(b.length + 1).fill(0));
  for (let i = a.length - 1; i >= 0; i--)
    for (let j = b.length - 1; j >= 0; j--) same[i]![j] = a[i] === b[j] ? same[i + 1]![j + 1]! + 1 : Math.max(same[i + 1]![j]!, same[i]![j + 1]!);

  const result = { before: [] as Piece[], after: [] as Piece[], merged: [] as MergedPiece[] };
  const add = (to: Piece[], text: string, changed: boolean) => {
    const last = to.at(-1);
    if (last?.changed === changed) last.text += text;
    else to.push({ text, changed });
  };
  const merge = (text: string, mark: MergedPiece['mark']) => {
    const last = result.merged.at(-1);
    if (last?.mark === mark) last.text += text;
    else result.merged.push({ text, mark });
  };
  let [i, j] = [0, 0];
  while (i < a.length || j < b.length) {
    if (i < a.length && j < b.length && a[i] === b[j]) {
      merge(a[i]!, null);
      add(result.before, a[i++]!, false);
      add(result.after, b[j++]!, false);
    } else if (j === b.length || (i < a.length && same[i + 1]![j]! >= same[i]![j + 1]!)) {
      merge(a[i]!, 'del');
      add(result.before, a[i++]!, true);
    } else {
      merge(b[j]!, 'ins');
      add(result.after, b[j++]!, true);
    }
  }
  return result;
}
