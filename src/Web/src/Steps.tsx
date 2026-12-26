import { useState } from 'react';
import { ApiError, getStep, type Run, type StepDetail } from './api';

interface Props {
  run: Run;
  /** The recorded run brings its own details. */
  loadStep?: (index: number) => Promise<StepDetail>;
}

/** What the agent has done so far, one line for each step. */
export function Steps({ run, loadStep = (index) => getStep(run.id, index) }: Props) {
  const running = run.status === 'Running';
  const tokens = run.steps.reduce((sum, s) => sum + (s.tokens ?? 0), 0);
  const total = `${run.steps.length} ${run.steps.length === 1 ? 'step' : 'steps'}, ${tokens.toLocaleString('en')} tokens`;
  return (
    <section className="step stack" aria-labelledby="watch">
      <h2 id="watch" tabIndex={-1}>3. Watch the agent</h2>
      <p role="status" className={running ? 'working' : undefined}>{running ? `The agent is working. ${total} so far.` : `The agent has stopped. ${total}.`}</p>
      {/* A new key opens the list while the agent works and closes it afterwards; in between, the visitor decides. */}
      <details key={String(running)} open={running} className="log">
        <summary>What the agent did</summary>
        <ol>
          {run.steps.map((step, index) => (
            <li key={index}>
              <span className={step.by === 'model' ? 'by model' : 'by'}>{step.by === 'model' ? 'AI model' : 'Code'}</span>
              <Detail text={step.text} tokens={step.tokens} load={() => loadStep(index)} />
            </li>
          ))}
        </ol>
      </details>
    </section>
  );
}

function Detail({ text, tokens, load }: { text: string; tokens: number | null; load: () => Promise<StepDetail> }) {
  const [detail, setDetail] = useState<StepDetail | string | null>(null);
  const open = () => {
    if (detail !== null && typeof detail !== 'string') return;
    load().then(setDetail, (error: unknown) => setDetail(error instanceof ApiError ? error.message : 'The details cannot be shown.'));
  };
  return (
    <details onToggle={(e) => { if (e.currentTarget.open) open(); }}>
      <summary>{text}{tokens !== null && <span className="note"> {tokens.toLocaleString('en')} tokens</span>}</summary>
      {detail === null ? <p className="note">Loading…</p> : typeof detail === 'string' ? <p className="note">{detail}</p> : (
        <>
          <h4>What it was given</h4>
          <pre tabIndex={0}>{JSON.stringify(detail.input ?? null, null, 2)}</pre>
          <h4>What it answered</h4>
          <pre tabIndex={0}>{JSON.stringify(detail.output ?? null, null, 2)}</pre>
        </>
      )}
    </details>
  );
}
