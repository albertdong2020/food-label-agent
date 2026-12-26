import { useEffect, useRef, useState } from 'react';
import { ApiError, type Catalog, type Citation, type Issue, type Proposal, type Run } from './api';
import { compare, placeName, toPlaces, willRewrite, type Piece, type Place } from './places';

const SHOWN_QUOTES = 2;
const MAX_REASON = 300; // VisitorEndpoints.MaxReasonLength

export interface Actions {
  approve: (id: string) => Promise<void>;
  reject: (id: string, reason: string) => Promise<void>;
  undo: (id: string) => Promise<void>;
  goOn: () => void;
}

interface Props {
  run: Run;
  proposals: Proposal[];
  entries: Catalog['entries'];
  /** Without actions, it can only be read: the recorded run. */
  actions?: Actions;
  busy?: boolean;
  problem?: string | null;
  /** Set for the owner: approved drafts go to the real Contentful, at this address. */
  contentUrl?: string | null;
}

export function Review({ run, proposals, entries, actions, busy = false, problem, contentUrl = null }: Props) {
  if (!run.report) return null;
  const places = toPlaces(run, proposals);
  const latest = places.flatMap((p) => p.drafts.at(-1) ?? []);
  const decided = latest.filter((p) => p.status !== 'Pending').length;
  const existing = run.report.issues.filter((i) => i.cause === 'existing');
  const working = run.status === 'Running';
  const rewrites = places.filter(willRewrite).length;

  return (
    <section className="step stack" aria-labelledby="review">
      <h2 id="review" tabIndex={-1}>4. Review the drafts</h2>
      {places.length === 0
        ? <p>The agent found nothing that this change makes wrong. Nothing has to be approved.</p>
        : (
          <p>
            This change makes {places.length === 1 ? '1 place' : `${places.length} places`} wrong or uncertain. The agent wrote a draft for {latest.length} of them.
            {actions && (contentUrl ? ' Approving saves a draft in the real Contentful, without publishing it.' : ' Approving saves a draft in your own private copy. Nothing real is changed.')}
          </p>
        )}

      {places.map((place) => <PlaceCard key={place.key} place={place} run={run} entries={entries} actions={working ? undefined : actions} contentUrl={contentUrl} />)}

      {actions && run.status === 'Waiting' && (
        <div className="next">
          <p role="status"><strong>{decided} of {latest.length} decided.</strong>{decided < latest.length && ' Approve or reject every draft to go on.'}</p>
          <button type="button" className="button primary" disabled={busy || decided < latest.length} onClick={actions.goOn}>
            {rewrites > 0 ? 'Rewrite with my reasons' : 'Finish'}
          </button>
          {problem && <p role="alert" className="message">{problem}</p>}
        </div>
      )}
      {run.status === 'Finished' && places.length > 0 && <Result drafts={latest} entries={entries} contentUrl={contentUrl} />}

      {existing.length > 0 && (
        <details>
          <summary>Already there before this change ({existing.length})</summary>
          <ul className="plain">
            {existing.map((issue, n) => {
              const { title, detail } = placeName(issue, entries);
              return <li key={n}><strong>{title}</strong>{detail && `, ${detail}`}<Finding issue={issue} sources={run.report?.sources} /></li>;
            })}
          </ul>
        </details>
      )}
      <details>
        <summary>What was not checked ({run.report.not_checked.length})</summary>
        <ul className="dots">{run.report.not_checked.map((text) => <li key={text}>{text}</li>)}</ul>
      </details>
    </section>
  );
}

function Result({ drafts, entries, contentUrl }: { drafts: Proposal[]; entries: Catalog['entries']; contentUrl: string | null }) {
  const approved = drafts.filter((d) => d.status === 'Approved');
  return (
    <div className="next">
      <h3>Finished</h3>
      {approved.length === 0 ? <p>No text was changed.</p> : (
        <>
          <p>{approved.length === 1 ? '1 text is' : `${approved.length} texts are`} {contentUrl ? 'saved as a draft in Contentful, to be published together with the new recipe:' : 'changed in a private copy. A company would publish them together with the new recipe:'}</p>
          <ul className="dots">
            {approved.map((d) => {
              const { title, detail } = placeName({ entry: d.entryId, field: d.field, locale: d.locale }, entries);
              return <li key={d.id}>{title}, {detail}</li>;
            })}
          </ul>
        </>
      )}
    </div>
  );
}

/** For the owner: drafts from earlier runs that are still in Contentful, also after a restart of the site. */
export function EarlierDrafts({ drafts, entries, contentUrl, undo }: { drafts: Proposal[]; entries: Catalog['entries']; contentUrl: string; undo: Actions['undo'] }) {
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const left = drafts.filter((d) => ['Approved', 'Applying', 'Undoing'].includes(d.status));
  if (left.length === 0) return null;
  const press = async (id: string) => {
    setBusy(true);
    setProblem(null);
    try {
      await undo(id);
    } catch (error) {
      setProblem(error instanceof ApiError ? error.message : 'Something went wrong. Please try again.');
    } finally {
      setBusy(false);
    }
  };
  return (
    <section className="step stack" aria-labelledby="earlier">
      <h2 id="earlier">Drafts from earlier runs</h2>
      <p>You approved these before. Undo one to put the old text back, unless it was published since.</p>
      {problem && <p role="alert" className="message">{problem}</p>}
      <ul className="plain">
        {left.map((d) => {
          const { title, detail } = placeName({ entry: d.entryId, field: d.field, locale: d.locale }, entries);
          return (
            <li key={d.id}>
              <strong>{title}</strong>, {detail}
              <div className="actions">
                {d.status === 'Approved'
                  ? <button type="button" className="button outline" disabled={busy} aria-label={`Undo: ${title}, ${detail}`} onClick={() => void press(d.id)}>Undo</button>
                  : <span className="why">The connection failed while saving. Please check this text in Contentful.</span>}
                <a href={contentUrl + d.entryId} target="_blank" rel="noopener noreferrer">Open it in Contentful</a>
              </div>
            </li>
          );
        })}
      </ul>
    </section>
  );
}

function Finding({ issue, sources }: { issue: Issue; sources?: Record<string, string> }) {
  const quotes = issue.citations.map((c) => <Quote key={c.reference + c.quote} citation={c} version={sources?.[c.reference]} />);
  return (
    <div className="finding">
      <p>{issue.explanation}</p>
      {issue.suggestion && <p className="note">Possible wording from the AI model: {issue.suggestion}</p>}
      {quotes.slice(0, SHOWN_QUOTES)}
      {quotes.length > SHOWN_QUOTES && (
        <details>
          <summary>{quotes.length - SHOWN_QUOTES} more official {quotes.length - SHOWN_QUOTES === 1 ? 'quote' : 'quotes'}</summary>
          <div className="finding">{quotes.slice(SHOWN_QUOTES)}</div>
        </details>
      )}
    </div>
  );
}

const isOfficial = (url: string) => /^https:\/\/(www\.canada\.ca|laws-lois\.justice\.gc\.ca)\//.test(url);

function Quote({ citation, version }: { citation: Citation; version?: string }) {
  return (
    <figure className="official">
      <blockquote>{citation.quote}</blockquote>
      <figcaption className="note">
        {isOfficial(citation.url) ? <a href={citation.url} target="_blank" rel="noopener noreferrer">{citation.reference}</a> : citation.reference}
        {version && `. ${version}`}
      </figcaption>
    </figure>
  );
}

const statusText: Record<Proposal['status'], string> = {
  Pending: 'Your decision', Applying: 'Saving', Approved: 'Approved', Rejected: 'Rejected', Outdated: 'Cancelled', Undoing: 'Undoing', Undone: 'Undone',
};

function PlaceCard({ place, run, entries, actions, contentUrl }: { place: Place; run: Run; entries: Catalog['entries']; actions?: Actions; contentUrl: string | null }) {
  const { title, detail } = placeName(place, entries);
  const draft = place.drafts.at(-1);
  const failed = place.fix && place.fix.new === null && place.fix.problem;
  const rule = place.fix?.suggested_rule?.text;
  const issues = place.issues.filter((i, n, all) => all.findIndex((o) => o.explanation === i.explanation) === n);
  return (
    <article className="card" aria-label={[title, detail].filter(Boolean).join(', ')}>
      <header>
        <div><h3>{title}</h3>{detail && <p className="note">{detail}</p>}</div>
        <span className={`tag ${draft?.status.toLowerCase() ?? 'person'}`}>{draft ? statusText[draft.status] : 'Needs a person'}</span>
      </header>
      {issues.map((issue, n) => <Finding key={n} issue={issue} sources={run.report?.sources} />)}
      {place.drafts.slice(0, -1).map((old) => (
        <details key={old.id}>
          <summary>First draft, rejected</summary>
          {old.note && <p>Reason: {old.note}</p>}
          <Comparison draft={old} />
        </details>
      ))}
      {draft && <Comparison draft={draft} />}
      {draft && <Decision key={draft.id} draft={draft} product={run.change.product} canRewrite={place.drafts.length === 1} actions={actions} contentUrl={contentUrl} />}
      {willRewrite(place) && run.status === 'Running' && <p className="working">The agent is working on a new draft.</p>}
      {failed && <p className="why">The agent could not write a draft that passes the checks, so a person has to. {failed}</p>}
      {rule && <p className="note">The agent suggests this company rule: “{rule}” It has no effect here. A rule would affect every later draft, so a person at the company has to confirm it. That belongs in a company’s internal tools, not in this demo. I tested it with scripts instead.</p>}
    </article>
  );
}

function Comparison({ draft }: { draft: Proposal }) {
  const { before, after } = compare(draft.oldValue, draft.newValue);
  return (
    <div className="comparison">
      <div><h4>Before</h4><Text pieces={before} as="del" lang={draft.locale} /></div>
      <div><h4>After</h4><Text pieces={after} as="ins" lang={draft.locale} /></div>
    </div>
  );
}

function Text({ pieces, as: Mark, lang }: { pieces: Piece[]; as: 'del' | 'ins'; lang: string }) {
  if (pieces.length === 0) return <p className="note">Empty</p>;
  return <p className="text" lang={lang}>{pieces.map((p, n) => (p.changed ? <Mark key={n}>{p.text}</Mark> : p.text))}</p>;
}

function Decision({ draft, product, canRewrite, actions, contentUrl }: { draft: Proposal; product: string; canRewrite: boolean; actions?: Actions; contentUrl: string | null }) {
  const [rejecting, setRejecting] = useState(false);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const outcome = useRef<HTMLParagraphElement>(null);
  const acted = useRef(false);

  // The button that was pressed is gone, so the focus moves to the outcome.
  useEffect(() => {
    if (acted.current) outcome.current?.focus();
    acted.current = false;
  }, [draft.status]);

  const act = async (action: () => Promise<void>) => {
    setBusy(true);
    setProblem(null);
    acted.current = true;
    try {
      await action();
    } catch (error) {
      setProblem(error instanceof ApiError ? error.message : 'Something went wrong. Please try again.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="decision">
      {draft.status !== 'Pending' && (
        <p ref={outcome} tabIndex={-1}>
          <strong>{statusText[draft.status]}.</strong>
          {draft.status === 'Approved' && ' Saved as a draft.'}
          {draft.status === 'Undone' && ' The old text is back.'}
          {draft.note && ` ${draft.status === 'Rejected' ? 'Reason: ' : ''}${draft.note}`}
        </p>
      )}
      {actions && draft.status === 'Approved' && (
        <div className="actions">
          <button type="button" className="button outline" disabled={busy} onClick={() => act(() => actions.undo(draft.id))}>Undo</button>
          <a href={`/products/${product}/`}>See it on the product page</a>
          {contentUrl && <a href={contentUrl + draft.entryId} target="_blank" rel="noopener noreferrer">Open it in Contentful</a>}
          <span className="note">You cannot approve this draft again after undoing it.</span>
        </div>
      )}
      {actions && draft.status === 'Pending' && !rejecting && (
        <div className="actions">
          <button type="button" className="button primary" disabled={busy} onClick={() => act(() => actions.approve(draft.id))}>Approve</button>
          <button type="button" className="button outline" disabled={busy} onClick={() => (canRewrite ? setRejecting(true) : void act(() => actions.reject(draft.id, '')))}>{canRewrite ? 'Reject…' : 'Reject'}</button>
          {!canRewrite && <span className="note">The agent rewrites a text once, so this is the last draft.</span>}
        </div>
      )}
      {actions && draft.status === 'Pending' && rejecting && (
        <form className="stack" onSubmit={(e) => { e.preventDefault(); void act(() => actions.reject(draft.id, reason.trim())); }}>
          <label htmlFor={`reason-${draft.id}`}>What should be different? (optional)</label>
          <textarea id={`reason-${draft.id}`} rows={3} maxLength={MAX_REASON} autoFocus value={reason} onChange={(e) => setReason(e.target.value)} aria-describedby={`hint-${draft.id}`} />
          <p id={`hint-${draft.id}`} className="note">{reason.length} of {MAX_REASON} characters. With a reason, the agent writes one new draft. Without one, the old text stays.</p>
          <div className="actions">
            <button type="submit" className="button primary" disabled={busy}>{reason.trim() ? 'Reject and ask for a new draft' : 'Reject'}</button>
            <button type="button" className="text-button" disabled={busy} onClick={() => setRejecting(false)}>Cancel</button>
          </div>
        </form>
      )}
      {problem && <p role="alert" className="message">{problem}</p>}
    </div>
  );
}
