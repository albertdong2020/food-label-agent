import type { RecordedRun } from './recording';
import { nutrients } from './change';
import { NotHandled } from './ChangeForm';
import { Review } from './Review';
import { Steps } from './Steps';

export function Recorded({ recording }: { recording: RecordedRun }) {
  const { form, run } = recording;
  const day = new Date(`${recording.recorded}T12:00:00`).toLocaleDateString('en-CA', { year: 'numeric', month: 'long', day: 'numeric' });
  return (
    <>
      <p className="banner">This is a recording of a real run on {day}. The notice, the answers of the model and the decisions of a person are shown as they were.</p>
      <section className="step stack">
        <h2 id="notice" tabIndex={-1}>1. The notice</h2>
        <blockquote className="letter">{recording.notice}</blockquote>
      </section>
      <section className="step stack">
        <h2>2. The confirmed change</h2>
        <p><strong>{form.product?.name}</strong>: {run.change.reason}</p>
        {form.values.map((v) => (
          <div key={v.nutrient} className="item"><h3>{nutrients[v.nutrient].name}</h3><blockquote>{v.quote}</blockquote>{v.note && <p className="note">{v.note}</p>}</div>
        ))}
        {form.notHandled.length > 0 && <NotHandled sentences={form.notHandled} />}
      </section>
      <Steps run={run} loadStep={async (index) => recording.details[index] ?? {}} />
      <Review run={run} proposals={recording.proposals} entries={recording.entries} />
    </>
  );
}
