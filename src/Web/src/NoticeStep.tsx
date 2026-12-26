import type { FormEvent } from 'react';
import type { SampleNotice } from './api';

const MAX_CHARACTERS = 1500; // NoticeTools.MaxLength

interface Props {
  notices: SampleNotice[];
  text: string;
  busy: boolean;
  problem: string | null;
  onText: (text: string) => void;
  onRead: () => void;
  onManual: () => void;
}

export function NoticeStep({ notices, text, busy, problem, onText, onRead, onManual }: Props) {
  const length = text.length;
  const tooLong = length > MAX_CHARACTERS;
  const isSample = notices.some((n) => n.text === text);
  const submit = (e: FormEvent) => {
    e.preventDefault();
    onRead();
  };
  return (
    <form className="stack step" onSubmit={submit}>
      <h2 id="notice">1. Choose a notice</h2>
      <p>
        Product development announces a recipe change by email. Pick one, change it if you like, or write your own in English
        or French. An AI model reads it, and code checks what the model read.
      </p>
      <div className="choices" role="group" aria-label="Notices">
        {notices.map((n) => (
          <button key={n.id} type="button" className="choice" aria-pressed={n.text === text} disabled={busy} onClick={() => onText(n.text)}>{n.title}</button>
        ))}
        <button type="button" className="choice" aria-pressed={text !== '' && !isSample} disabled={busy} onClick={() => { if (isSample) onText(''); document.getElementById('notice-text')?.focus(); }}>
          Write your own
        </button>
      </div>
      <label htmlFor="notice-text">Change notice</label>
      <textarea id="notice-text" rows={12} value={text} disabled={busy} onChange={(e) => onText(e.target.value)} aria-describedby="notice-count notice-privacy" aria-invalid={tooLong}
        placeholder="Name the product, and give the new amounts per serving or the ingredients that are added or removed." />
      <p id="notice-count" className={tooLong ? 'note bad' : 'note'}>
        {length.toLocaleString('en')} of {MAX_CHARACTERS.toLocaleString('en')} characters.{tooLong && ' Please shorten it.'}
      </p>
      <p id="notice-privacy" className="note">The text is sent to Azure OpenAI. Please do not enter personal or confidential information. <a href="/privacy/">Privacy</a></p>
      <div className="actions">
        <button type="submit" className="button primary" disabled={busy || text.trim() === '' || tooLong}>{busy ? 'Reading…' : 'Read the notice'}</button>
        <button type="button" className="text-button" disabled={busy} onClick={onManual}>Fill in the form myself</button>
      </div>
      {problem && <p role="alert" className="message">{problem}</p>}
    </form>
  );
}
