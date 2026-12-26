import type { NoticeForm, Proposal, Run, StepDetail } from './api';

/** One real run, saved by scripts/record-run.mjs. */
export interface RecordedRun {
  recorded: string;
  notice: string;
  form: NoticeForm;
  run: Run;
  details: StepDetail[];
  proposals: Proposal[];
  entries: Record<string, string>;
}

// The file is only loaded when a visitor asks for it. Without the file, the page does not offer it.
const load = import.meta.glob<RecordedRun>('./recordedRun.json', { import: 'default' })['./recordedRun.json'];

export const loadRecordedRun: (() => Promise<RecordedRun>) | undefined = load;
