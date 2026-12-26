import { useCallback, useEffect, useRef, useState } from 'react';
import * as api from './api';
import { ApiError, type Catalog, type Proposal, type Run, type RunRequest } from './api';
import { ChangeForm } from './ChangeForm';
import { emptyChange, fromNotice, toRequest, type Change } from './change';
import { Footer, Header } from './Frame';
import { NoticeStep } from './NoticeStep';
import { loadRecordedRun, type RecordedRun } from './recording';
import { Recorded } from './Recorded';
import { EarlierDrafts, Review, type Actions } from './Review';
import { Steps } from './Steps';

const POLL_MS = 1000;
const messageOf = (error: unknown) => (error instanceof ApiError ? error.message : 'Something went wrong. Please try again.');
const isOpen = (run: Run) => run.status === 'Running' || run.status === 'Waiting';
const newestFirst = (a: Run, b: Run) => b.createdAt.localeCompare(a.createdAt);

// Kept so that a run that failed can be started again, also after a reload.
const savedRequest = {
  key: (id: string) => `request-${id}`,
  save: (id: string, request: RunRequest) => { try { sessionStorage.setItem(savedRequest.key(id), JSON.stringify(request)); } catch { /* no storage: only "run it again" is missing */ } },
  load: (id: string): RunRequest | null => { try { return JSON.parse(sessionStorage.getItem(savedRequest.key(id)) ?? 'null') as RunRequest | null; } catch { return null; } },
};

/** What the sign-in brought back in the address, which is then removed. */
function takeSignInResult() {
  const result = new URLSearchParams(location.search).get('sign-in');
  if (result) history.replaceState(null, '', location.pathname);
  return result === 'not-owner' ? 'You signed in, but only the owner can write to the real content. You can use the demo as a visitor.'
    : result ? 'The sign-in did not work. Please try again.' : null;
}

export function App() {
  const [catalog, setCatalog] = useState<Catalog | null>(null);
  const [loadProblem, setLoadProblem] = useState<string | null>(null);
  const [recording, setRecording] = useState<RecordedRun | null>(null);
  const [notice, setNotice] = useState('');
  const [change, setChange] = useState<Change | null>(null); // null: no form yet
  const [run, setRun] = useState<Run | null>(null);
  const [others, setOthers] = useState<Run[]>([]); // runs that wait for this visitor, except the one shown
  const [proposals, setProposals] = useState<Proposal[]>([]);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [info, setInfo] = useState<string | null>(null);
  const [ended, setEnded] = useState<string | null>(null); // why the session is over
  const [contentUrl, setContentUrl] = useState<string | null>(null); // only for the owner, who writes to the real Contentful
  const [signIn] = useState(takeSignInResult);
  const [goTo, setGoTo] = useState<string | null>(null); // the heading that gets the focus when it is there

  const load = useCallback(async () => {
    setLoadProblem(null);
    try {
      setCatalog(await api.getCatalog());
      const session = await api.resumeSession();
      if (!session) return;
      setContentUrl(session.isOwner ? session.contentUrl : null);
      const [runs, all] = await Promise.all([api.getRuns(), api.getProposals()]);
      runs.sort(newestFirst);
      const current = runs.find(isOpen) ?? runs[0] ?? null;
      setProposals(all);
      setRun(current);
      setOthers(runs.filter((r) => isOpen(r) && r !== current));
    } catch (error) {
      setLoadProblem(messageOf(error));
    }
  }, []);
  useEffect(() => { void load(); }, [load]);

  useEffect(() => {
    if (!goTo) return;
    const heading = document.getElementById(goTo);
    if (!heading) return;
    heading.focus({ preventScroll: true });
    heading.scrollIntoView?.();
    setGoTo(null);
  });

  const fail = useCallback((error: unknown) => {
    if (error instanceof ApiError && error.sessionEnded) setEnded(error.message);
    else setProblem(messageOf(error));
  }, []);

  // Ask once a second while the agent works. When it stops, get the suggestions first, so that both appear together.
  const runningId = run?.status === 'Running' ? run.id : null;
  const shown = useRef<string | null>(null);
  shown.current = run?.id ?? null;
  useEffect(() => {
    if (!runningId) return;
    let timer: ReturnType<typeof setTimeout>;
    let stopped = false;
    const poll = async () => {
      try {
        const next = await api.getRun(runningId);
        const all = next.status === 'Running' ? null : await api.getProposals();
        if (stopped) return;
        setProblem(null);
        setRun(next);
        if (all) {
          setProposals(all);
          setGoTo(next.report && !next.problem ? 'review' : 'stopped');
          return;
        }
      } catch (error) {
        if (stopped) return;
        fail(error);
        if (error instanceof ApiError && error.sessionEnded) return;
      }
      timer = setTimeout(poll, POLL_MS);
    };
    timer = setTimeout(poll, POLL_MS);
    return () => { stopped = true; clearTimeout(timer); };
  }, [runningId, fail]);

  /** One request at a time, with its error shown next to the button. */
  const attempt = async (work: () => Promise<void>) => {
    setBusy(true);
    setProblem(null);
    try {
      await work();
    } catch (error) {
      fail(error);
    } finally {
      setBusy(false);
    }
  };

  const read = () => attempt(async () => {
    setChange(null);
    const form = await api.readNotice(notice);
    if (!form.isNotice) {
      setProblem(form.message);
      return;
    }
    setChange(fromNotice(form));
    setGoTo('confirm');
  });

  const start = (request: RunRequest) => attempt(async () => {
    const { run: next, isNew } = await api.startRun(request);
    savedRequest.save(next.id, request);
    const all = await api.getProposals();
    setProposals(all);
    setOthers((list) => list.filter((r) => r.id !== next.id));
    setInfo(isNew ? null : next.status === 'Running'
      ? 'The agent is already working on this change, so you are back in that run.'
      : 'This change is already waiting for your decisions, so you are back in that run. Nothing new was started.');
    setRun(next);
    setChange(null);
    setGoTo(next.status === 'Running' ? 'watch' : 'review');
  });

  const another = () => attempt(async () => {
    const runs = await api.getRuns();
    setOthers(runs.filter(isOpen).sort(newestFirst));
    setRun(null);
    setInfo(null);
    setChange(null);
    setGoTo('notice-text');
  });

  const goBackTo = (other: Run) => attempt(async () => {
    const [next, all] = await Promise.all([api.getRun(other.id), api.getProposals()]);
    setProposals(all);
    setRun(next);
    setOthers((list) => list.filter((r) => r.id !== next.id));
    setChange(null);
    setGoTo(next.status === 'Running' ? 'watch' : 'review');
  });

  /** The card shows its own error. Afterwards it has to show what the server has now, also if the server refused. */
  const decide = async (work: () => Promise<Proposal>) => {
    try {
      const done = await work();
      setProposals((all) => all.map((p) => (p.id === done.id ? done : p)));
    } catch (error) {
      if (error instanceof ApiError && error.sessionEnded) setEnded(error.message);
      else await api.getProposals().then(setProposals, () => {});
      throw error;
    }
  };

  const actions: Actions = {
    approve: (id) => decide(() => api.approve(id)),
    reject: (id, reason) => decide(() => api.reject(id, reason)),
    undo: (id) => decide(() => api.undo(id)),
    goOn: () => {
      if (!run) return;
      void attempt(async () => {
        const next = await api.continueRun(run.id);
        if (shown.current !== next.id) return;
        setInfo(null);
        setRun(next);
        setGoTo('watch');
      });
    },
  };

  const restart = () => {
    setEnded(null);
    setContentUrl(null);
    api.forgetOwner();
    setRun(null);
    setOthers([]);
    setProposals([]);
    setChange(null);
    setInfo(null);
    setProblem(null);
    setGoTo('notice-text');
  };

  const showRecording = async () => {
    try {
      setRecording(await loadRecordedRun!());
      setGoTo('notice');
    } catch {
      setLoadProblem('The recorded run cannot be loaded. Please try again.');
    }
  };
  const tryIt = () => {
    setRecording(null);
    setGoTo(run ? 'current' : 'notice-text');
  };

  const again = run && (run.status === 'Failed' || run.status === 'Lost') ? savedRequest.load(run.id) : null;
  const product = catalog?.products.find((p) => p.id === run?.change.product);

  return (
    <>
      <Header />
      <div className="hero">
        <div className="wrap">
          <h1 className="display">Check a recipe change before it goes live</h1>
          <p>
            A food company changes a recipe. Which labels, web pages and promotions are now wrong, in English and in French?
            This AI agent finds them, quotes the official Canadian rules and drafts corrections. You decide what is approved.
          </p>
          <div className="actions">
            <button type="button" className="button accent" onClick={tryIt}>Try it with a notice</button>
            {loadRecordedRun && <button type="button" className="button on-dark" onClick={() => void showRecording()}>See a recorded run</button>}
          </div>
          <p className="small-print">A personal project by Albert Dong. The products are fictional. {contentUrl ? 'You are the owner, so what you approve is written to Contentful.' : 'Nothing you do here changes real content.'}</p>
        </div>
      </div>

      <main id="main" className="wrap">
        {catalog?.isBackup && !recording && <p role="status" className="banner">The content system cannot be reached right now, so you see a saved copy of the products.</p>}
        {contentUrl && !ended && !recording && (
          <div className="banner actions">
            <p><strong>You are signed in as the owner.</strong> Approving saves a draft in the real Contentful. Nothing is published.</p>
            <button type="button" className="button outline" disabled={busy} onClick={() => void attempt(async () => { await api.signOut(); location.reload(); })}>Sign out</button>
          </div>
        )}
        {signIn && !contentUrl && <p role="alert" className="banner">{signIn}</p>}
        {loadProblem && (
          <div className="step stack">
            <p role="alert" className="message">{loadProblem}</p>
            <button type="button" className="button outline" onClick={() => void load()}>Try again</button>
          </div>
        )}

        {recording ? <Recorded recording={recording} /> : ended ? (
          <div className="step stack">
            <p role="alert" className="message">{ended} A session lasts two hours and also ends when the site restarts. {contentUrl ? 'Drafts you approved are still in Contentful. Sign in again to undo them.' : 'Drafts you approved were only in that session.'}</p>
            <button type="button" className="button primary" onClick={restart}>Start again</button>
          </div>
        ) : catalog && (run ? (
          <>
            <section className="step stack current">
              <h2 id="current" tabIndex={-1}>{product?.name ?? run.change.product}</h2>
              <p>{run.change.reason}</p>
              <p><a href={`/products/${run.change.product}/`}>See the product page</a></p>
              {info && <p role="status" className="banner">{info}</p>}
              {run.status !== 'Running' && <button type="button" className="text-button" disabled={busy} onClick={() => void another()}>Check another change</button>}
            </section>
            <Steps run={run} />
            {run.problem && (
              <section className="step stack">
                <h2 id="stopped" tabIndex={-1}>The run did not finish</h2>
                <p role="alert" className="message">{run.problem}</p>
                {again && <button type="button" className="button primary" disabled={busy} onClick={() => void start(again)}>Run it again</button>}
              </section>
            )}
            {/* While waiting, Review shows the problem next to its button. */}
            {problem && run.status !== 'Waiting' && <p role="alert" className="message">{problem}</p>}
            <Review run={run} proposals={proposals} entries={catalog.entries} actions={actions} busy={busy} problem={problem} contentUrl={contentUrl} />
          </>
        ) : (
          <>
            {others.length > 0 && (
              <section className="step stack banner">
                <h2>Waiting for your decisions</h2>
                <ul className="plain">
                  {others.map((r) => (
                    <li key={r.id}>
                      {catalog.products.find((p) => p.id === r.change.product)?.name}: {r.change.reason}{' '}
                      <button type="button" className="text-button small" disabled={busy} onClick={() => void goBackTo(r)}>Go back to it</button>
                    </li>
                  ))}
                </ul>
              </section>
            )}
            <NoticeStep notices={catalog.notices} text={notice} busy={busy} problem={change ? null : problem}
              onText={(text) => { setNotice(text); setChange(null); setProblem(null); }} onRead={() => void read()}
              onManual={() => { setProblem(null); setChange(emptyChange); setGoTo('confirm'); }} />
            {change && <ChangeForm change={change} catalog={catalog} busy={busy} problem={problem} onChange={setChange} onRun={() => void start(toRequest(change))} />}
          </>
        ))}
        {contentUrl && catalog && !ended && !recording && <EarlierDrafts drafts={proposals.filter((p) => !run?.proposals.includes(p.id))} entries={catalog.entries} contentUrl={contentUrl} undo={actions.undo} />}
      </main>
      <Footer signIn={!!catalog?.hasSignIn && !contentUrl} />
    </>
  );
}
