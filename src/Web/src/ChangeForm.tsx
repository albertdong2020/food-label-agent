import { useRef, type FormEvent, type ReactNode } from 'react';
import type { Catalog, Nutrient, Product } from './api';
import { isOpen, nutrients, whyNotReady, withProduct, type Change, type ChangeItem, type IngredientItem, type ValueItem } from './change';

interface Props {
  change: Change;
  catalog: Catalog;
  busy: boolean;
  problem: string | null;
  onChange: (change: Change) => void;
  onRun: () => void;
}

/** Shows what was read from the notice. Nothing runs until a person has settled every item and confirmed. */
export function ChangeForm({ change, catalog, busy, problem, onChange, onRun }: Props) {
  const added = useRef(0);
  const product = catalog.products.find((p) => p.id === change.product);
  const notReady = whyNotReady(change);

  // Whatever is edited, the person has to confirm again.
  const edit = (next: Change) => onChange({ ...next, confirmed: false });
  const update = (item: ChangeItem) => edit({ ...change, items: change.items.map((i) => (i.key === item.key ? item : i)) });
  const add = (item: ChangeItem) => edit({ ...change, items: [...change.items, item] });
  const leaveOut = (item: ChangeItem) =>
    item.source ? update({ ...item, skipped: !item.skipped }) : edit({ ...change, items: change.items.filter((i) => i.key !== item.key) });

  const extra = () => ({ key: `extra-${added.current++}`, source: null, skipped: false });
  const addValue = (nutrient: Nutrient) => add({ ...extra(), kind: 'value', nutrient, value: '', unrounded: '' });
  const addIngredient = (kind: 'add' | 'remove') => add({ ...extra(), kind, id: '' });
  const unused = (Object.keys(nutrients) as Nutrient[]).filter((n) => !change.items.some((i) => i.kind === 'value' && i.nutrient === n));

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!notReady && change.confirmed) onRun();
  };

  return (
    <form className="stack step" onSubmit={submit}>
      <h2 id="confirm" tabIndex={-1}>2. Confirm the change</h2>
      <p>The agent only starts after you confirm. Compare each item with the words of the notice.</p>

      <div className={change.product ? 'item' : 'item open'}>
        <label htmlFor="product">Product</label>
        <select id="product" value={change.product} disabled={busy} onChange={(e) => edit(withProduct(change, catalog.products.find((p) => p.id === e.target.value)))}>
          <option value="">Choose a product</option>
          {catalog.products.map((p) => <option key={p.id} value={p.id}>{p.name} ({p.sku})</option>)}
        </select>
        {product && <p className="note">One serving is {product.serving}.</p>}
        {change.productProblem && (
          <p className="why">{change.productProblem}{product && ' You chose the product, so please compare the current amounts below with the notice as well.'}</p>
        )}
      </div>

      {change.items.map((item) => (
        <Item key={item.key} item={item} onLeaveOut={() => leaveOut(item)} busy={busy}>
          {item.kind === 'value'
            ? <Amount item={item} product={product} disabled={busy || item.skipped} onChange={update} />
            : <IngredientChoice item={item} product={product} catalog={catalog} disabled={busy || item.skipped} onChange={update} />}
        </Item>
      ))}

      <div className="actions add">
        {unused.length > 0 && (
          <select aria-label="Add another amount" value="" disabled={busy} onChange={(e) => addValue(e.target.value as Nutrient)}>
            <option value="">Add an amount…</option>
            {unused.map((n) => <option key={n} value={n}>{nutrients[n].name}</option>)}
          </select>
        )}
        <button type="button" className="text-button" disabled={busy} onClick={() => addIngredient('add')}>Add a new ingredient</button>
        <button type="button" className="text-button" disabled={busy || !product?.ingredients} onClick={() => addIngredient('remove')}>Take out an ingredient</button>
      </div>

      {change.notHandled.length > 0 && <NotHandled sentences={change.notHandled} />}

      <label className="confirm">
        <input type="checkbox" checked={change.confirmed} disabled={busy || notReady !== null} onChange={(e) => onChange({ ...change, confirmed: e.target.checked })} />
        I checked every item
      </label>
      <div className="actions">
        <button type="submit" className="button primary" disabled={busy || notReady !== null || !change.confirmed}>{busy ? 'Starting…' : 'Run the agent'}</button>
        <span className="note" role="status">{notReady ?? (change.confirmed ? '' : 'Please confirm first.')}</span>
      </div>
      {problem && <p role="alert" className="message">{problem}</p>}
    </form>
  );
}

/** Some of these are only background, but the model may not decide that alone. */
export function NotHandled({ sentences }: { sentences: string[] }) {
  return (
    <div className="item open">
      <h3>Not checked here</h3>
      <p className="note">The notice also says this. The agent does not check it, so please read it yourself.</p>
      <ul className="quotes">{sentences.map((words) => <li key={words}>{words}</li>)}</ul>
    </div>
  );
}

const nameOf = (item: ChangeItem) => (item.kind === 'value' ? nutrients[item.nutrient].name : item.kind === 'add' ? 'New ingredient' : 'Ingredient taken out');

function Item({ item, busy, children, onLeaveOut }: { item: ChangeItem; busy: boolean; children: ReactNode; onLeaveOut: () => void }) {
  const name = nameOf(item);
  return (
    <fieldset className={`item${isOpen(item) ? ' open' : ''}${item.skipped ? ' skipped' : ''}`}>
      <legend>{name}</legend>
      {children}
      {item.source?.quote && <blockquote>{item.source.quote}</blockquote>}
      {item.source?.problem && !item.skipped && <p className="why">{item.source.problem}</p>}
      {item.source?.note && !item.skipped && <p className="note">{item.source.note}</p>}
      <button type="button" className="text-button small" disabled={busy} onClick={onLeaveOut} aria-label={`${name}: ${leaveOutText(item)}`}>{leaveOutText(item)}</button>
    </fieldset>
  );
}

const leaveOutText = (item: ChangeItem) => (!item.source ? 'Remove' : item.skipped ? 'Put back' : 'Not part of this change');

function Amount({ item, product, disabled, onChange }: { item: ValueItem; product?: Product; disabled: boolean; onChange: (item: ValueItem) => void }) {
  const { name, unit, field } = nutrients[item.nutrient];
  const current = (key: typeof field) => (product ? `${product.current[key]} ${unit}` : 'choose the product');
  const isSodium = item.nutrient === 'Sodium';
  return (
    <div className="amounts">
      <label>
        <span>{isSodium ? 'On the label' : 'New amount on the label'} <span className="note">now {current(field)}</span></span>
        <span className="amount"><input inputMode="decimal" value={item.value} disabled={disabled} aria-label={`${name} on the label, ${unit}`} onChange={(e) => onChange({ ...item, value: e.target.value })} /> {unit}</span>
      </label>
      {isSodium && (
        <label>
          <span>Before rounding <span className="note">now {current('unroundedSodiumMilligrams')}</span></span>
          <span className="amount"><input inputMode="decimal" value={item.unrounded} disabled={disabled} aria-label={`${name} before rounding, ${unit}`} onChange={(e) => onChange({ ...item, unrounded: e.target.value })} /> {unit}</span>
        </label>
      )}
    </div>
  );
}

function IngredientChoice({ item, product, catalog, disabled, onChange }: { item: IngredientItem; product?: Product; catalog: Catalog; disabled: boolean; onChange: (item: IngredientItem) => void }) {
  const options = item.kind === 'add'
    ? catalog.ingredients.map((i) => ({ id: i.id, text: `${i.english} / ${i.french}` }))
    : (product?.ingredients ?? []).map((i) => ({ id: i, text: i }));
  return (
    <select aria-label={nameOf(item)} value={item.id} disabled={disabled} onChange={(e) => onChange({ ...item, id: e.target.value })}>
      <option value="">{item.kind === 'remove' && !product ? 'Choose the product first' : 'Choose an ingredient'}</option>
      {options.map((o) => <option key={o.id} value={o.id}>{o.text}</option>)}
    </select>
  );
}
