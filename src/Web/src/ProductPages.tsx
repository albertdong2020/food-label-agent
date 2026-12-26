import { useEffect, useState, type ReactNode } from 'react';
import { ApiError, getCatalog, getProduct, type Category, type Locale, type ProductContent, type ProductDetails } from './api';
import { Footer, Header } from './Frame';
import { compare } from './places';

const categories: [Category, string][] = [['Soup', 'Soups'], ['Cereal', 'Cereals'], ['SnackBar', 'Snack bars'], ['Yogurt', 'Yogurts'], ['FrozenEntree', 'Frozen entrées']];

/** The words around the product, in the language of the product. */
const words = {
  'en-CA': {
    nutrition: 'Nutrition', serving: 'Per', saturatedFatGrams: 'Saturated fat', transFatGrams: 'Trans fat', sugarsGrams: 'Sugars', sodiumMilligrams: 'Sodium', calciumMilligrams: 'Calcium',
    ingredients: 'Ingredients', allergens: 'Allergens', noAllergens: 'The label has no allergen statement.', Product: 'On the website', Recipe: 'Recipe', newsletter: 'Newsletter', social: 'Social media', store: 'In the store',
  },
  'fr-CA': {
    nutrition: 'Valeur nutritive', serving: 'Pour', saturatedFatGrams: 'Lipides saturés', transFatGrams: 'Lipides trans', sugarsGrams: 'Sucres', sodiumMilligrams: 'Sodium', calciumMilligrams: 'Calcium',
    ingredients: 'Ingrédients', allergens: 'Allergènes', noAllergens: 'L’étiquette ne porte aucune déclaration d’allergènes.', Product: 'Sur le site Web', Recipe: 'Recette', newsletter: 'Infolettre', social: 'Médias sociaux', store: 'En magasin',
  },
};
const nutrients = ['saturatedFatGrams', 'transFatGrams', 'sugarsGrams', 'sodiumMilligrams', 'calciumMilligrams'] as const;
const symbols: Record<ProductDetails['frontSymbolNutrients'][number], string> = { SaturatedFat: 'Sat fat / Gras sat.', Sugars: 'Sugars / Sucres', Sodium: 'Sodium' };

/** Loads once. `error` can be shown as it is. */
function useLoaded<T>(load: () => Promise<T>) {
  const [state, setState] = useState<{ data?: T; error?: string }>({});
  useEffect(() => {
    load().then((data) => setState({ data }), (e: unknown) => setState({ error: e instanceof ApiError ? e.message : 'Something went wrong. Please try again.' }));
  }, []);
  return state;
}

function Frame({ error, isBackup, children }: { error?: string; isBackup?: boolean; children: ReactNode }) {
  return (
    <>
      <Header />
      <main id="main" className="wrap">
        {isBackup && <p role="status" className="banner">The content system cannot be reached right now, so you see a saved copy of the products.</p>}
        {error && <div className="step stack"><p role="alert" className="message">{error}</p><a href="/products/">All products</a></div>}
        {children}
      </main>
      <Footer />
    </>
  );
}

const Fictional = () => <p className="note">The products are fictional. Some labels and texts contain mistakes on purpose, such as a claim that does not fit the nutrition symbol, or instructions to an AI. They are there to test the agent.</p>;

export function ProductList() {
  const { data, error } = useLoaded(getCatalog);
  return (
    <Frame error={error} isBackup={data?.isBackup}>
      {data && (
        <div className="step stack">
          <h1 className="display">Products</h1>
          <p>This is the content that the agent checks. Each page is built from the same entries in Contentful, the content system: the label, the web texts, recipes and promotions.</p>
          <Fictional />
          {categories.map(([category, title]) => (
            <section key={category} className="stack" aria-labelledby={category}>
              <h2 id={category}>{title}</h2>
              <ul className="shelf">
                {data.products.filter((p) => p.category === category).map((p) => <li key={p.id}><a href={`/products/${p.id}/`}>{p.name}</a></li>)}
              </ul>
            </section>
          ))}
        </div>
      )}
    </Frame>
  );
}

export function ProductPage({ id }: { id: string }) {
  const { data, error } = useLoaded(() => getProduct(id));
  const [locale, setLocale] = useState<Locale>('en-CA');
  const [showPublished, setShowPublished] = useState(false);
  const yours = data?.yours && !showPublished ? data.yours : null;

  const name = data?.published.product.name['en-CA'];
  useEffect(() => { if (name) document.title = `${name} | Food label agent`; }, [name]);

  return (
    <Frame error={error} isBackup={data?.isBackup}>
      {data && (
        <div className="step">
          <div className="stack">
            <a href="/products/">All products</a>
            <Fictional />
            <div className="actions">
              <div className="choices" role="group" aria-label="Language">
                <button type="button" className="choice" aria-pressed={locale === 'en-CA'} onClick={() => setLocale('en-CA')}>English</button>
                <button type="button" className="choice" lang="fr-CA" aria-pressed={locale === 'fr-CA'} onClick={() => setLocale('fr-CA')}>Français</button>
              </div>
              {data.yours && (
                <div className="choices" role="group" aria-label="Version">
                  <button type="button" className="choice" aria-pressed={showPublished} onClick={() => setShowPublished(true)}>Published</button>
                  <button type="button" className="choice" aria-pressed={!showPublished} onClick={() => setShowPublished(false)}>With your approved changes</button>
                </div>
              )}
            </div>
            {yours && (
              <p role="status" className="banner">
                Only you can see this version. Removed words are crossed out and new words are green. It only has the texts you approved: the amounts, the ingredients and the nutrition symbol are still those of the old recipe. <a href="/">Back to the agent</a>
              </p>
            )}
          </div>
          <Content shown={yours ?? data.published} published={data.published} locale={locale} />
        </div>
      )}
    </Frame>
  );
}

function Content({ shown, published, locale }: { shown: ProductContent; published: ProductContent; locale: Locale }) {
  const t = words[locale];
  const { product } = shown;
  const old = published.product;
  const number = (n: number) => n.toLocaleString(locale, { maximumFractionDigits: 2 });
  const oldClaims = old.frontClaims[locale];
  const claims = product.frontClaims[locale];
  return (
    <article className="product" lang={locale}>
      <section className="pack">
        <h1 className="display"><Marked before={old.name[locale]} after={product.name[locale]} /></h1>
        {claims.length + oldClaims.length > 0 && (
          <ul className="claims">
            {oldClaims.filter((c) => !claims.includes(c)).map((c) => <li key={c}><del>{c}</del></li>)}
            {claims.map((c) => <li key={c}>{oldClaims.includes(c) ? c : <ins>{c}</ins>}</li>)}
          </ul>
        )}
        {product.frontSymbolNutrients.length > 0 && (
          <div className="symbol">
            <p>High in / Élevé en</p>
            <ul>{product.frontSymbolNutrients.map((n) => <li key={n}>{symbols[n]}</li>)}</ul>
          </div>
        )}
      </section>

      <section>
        <h2>{t.nutrition}</h2>
        <table>
          <caption className="skip">{t.nutrition}</caption>
          <tbody>
            <tr><th scope="row">{t.serving}</th><td>{number(product.servingSizeValue)} {product.servingSizeUnit}</td></tr>
            {nutrients.map((n) => <tr key={n}><th scope="row">{t[n]}</th><td>{number(product[n])} {n.endsWith('Grams') && !n.endsWith('Milligrams') ? 'g' : 'mg'}</td></tr>)}
          </tbody>
        </table>
      </section>

      <section>
        <h2>{t.ingredients}</h2>
        <p><Marked before={old.ingredients[locale]} after={product.ingredients[locale]} /></p>
      </section>
      <section>
        <h2>{t.allergens}</h2>
        <p>{product.allergenStatement[locale] || old.allergenStatement[locale] ? <Marked before={old.allergenStatement[locale]} after={product.allergenStatement[locale]} /> : t.noAllergens}</p>
      </section>

      {shown.pages.map((page, n) => (
        <Copy key={page.id} kind={t[page.pageType]} title={page.title[locale]} body={page.body[locale]} oldTitle={published.pages[n]!.title[locale]} oldBody={published.pages[n]!.body[locale]} />
      ))}
      {shown.promos.map((promo, n) => (
        <Copy key={promo.id} kind={t[promo.channel as 'newsletter'] ?? promo.channel} title={promo.headline[locale]} body={promo.body[locale]} oldTitle={published.promos[n]!.headline[locale]} oldBody={published.promos[n]!.body[locale]} />
      ))}
    </article>
  );
}

function Copy({ kind, title, body, oldTitle, oldBody }: { kind: string; title: string; body: string; oldTitle: string; oldBody: string }) {
  return (
    <section>
      <p className="note">{kind}</p>
      <h2><Marked before={oldTitle} after={title} /></h2>
      <p className="text"><Marked before={oldBody} after={body} /></p>
    </section>
  );
}

function Marked({ before, after }: { before: string; after: string }) {
  if (before === after) return after;
  return compare(before, after).merged.map(({ text, mark: Mark }, n) => (Mark ? <Mark key={n}>{text}</Mark> : text));
}
