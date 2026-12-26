// Runs one sample notice once through the real agent and saves everything for the page (src/recording.ts → src/recordedRun.json).
// You decide about each suggestion here, so the recording shows real decisions. First start the server and the agent:
//   dotnet run --project src/FoodLabel.McpServer
//   python -m food_label_agent.service      (in the agent folder, with AZURE_OPENAI_ENDPOINT set)
// Settings: SITE (default http://localhost:5190), NOTICE (default sodium-up), OUT (another file).
import { writeFile } from 'node:fs/promises';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';

const site = process.env.SITE ?? 'http://localhost:5190';
const noticeId = process.env.NOTICE ?? 'sodium-up';
const out = process.env.OUT ?? fileURLToPath(new URL('../src/recordedRun.json', import.meta.url));
let cookie = '';
let csrf = '';

const input = createInterface({ input: process.stdin });
const lines = input[Symbol.asyncIterator]();
const ask = async (question) => {
  process.stdout.write(question);
  const { value, done } = await lines.next();
  if (done) stop('\nNo more input. Nothing was saved.');
  return value.trim();
};

const catalog = await call('GET', '/api/catalog');
const notice = catalog.notices.find((n) => n.id === noticeId) ?? stop(`There is no sample notice "${noticeId}".`);
csrf = (await call('POST', '/api/visitor')).csrfToken;

console.log(`Reading the notice "${notice.title}".`);
const form = await call('POST', '/api/notices', { text: notice.text });
const items = [...form.values, ...form.add, ...form.remove];
if (!form.isNotice || !form.product?.id || items.some((i) => i.problem)) {
  console.log(JSON.stringify(form, null, 2));
  stop('The form has items that need a person, so this notice is not a good example. Nothing was saved.');
}
const fields = { Sodium: 'sodiumMilligrams', SaturatedFat: 'saturatedFatGrams', TransFat: 'transFatGrams', Sugars: 'sugarsGrams', Calcium: 'calciumMilligrams' };
const changes = Object.fromEntries(form.values.flatMap((v) => [[fields[v.nutrient], v.value], ...(v.nutrient === 'Sodium' ? [['unroundedSodiumMilligrams', v.unrounded]] : [])]));
console.log(`\n${form.product.name}`);
for (const v of form.values) console.log(`  ${v.nutrient}: ${v.value} (before rounding: ${v.unrounded ?? '-'})  "${v.quote}"`);
for (const i of form.add) console.log(`  Add ${i.english}  "${i.quote}"`);
for (const i of form.remove) console.log(`  Remove ${i.english}  "${i.quote}"`);
if (form.notHandled.length > 0) {
  console.log('  Not checked here (the page shows these sentences too):');
  for (const words of form.notHandled) console.log(`    "${words}"`);
}
if ((await ask('Is this right? Start the run? (y/n) ')) !== 'y') stop('Nothing was started.');

let run = await call('POST', '/api/runs', {
  product: form.product.id, changes: form.values.length > 0 ? changes : null, add: form.add.map((i) => i.id), remove: form.remove.map((i) => i.id), confirmed: true,
});
run = await wait(run);
while (run.status === 'Waiting') {
  const pending = (await call('GET', '/api/proposals')).filter((p) => run.proposals.includes(p.id) && p.status === 'Pending');
  for (const p of pending) {
    console.log(`\n${catalog.entries[p.entryId]}, ${p.field}, ${p.locale}\n  Before: ${p.oldValue}\n  After:  ${p.newValue || '(empty)'}`);
    let answer;
    do answer = await ask('Approve or reject? (a/r) '); while (answer !== 'a' && answer !== 'r');
    if (answer === 'a') await call('POST', `/api/proposals/${p.id}/approve`);
    else await call('POST', `/api/proposals/${p.id}/reject`, { reason: (await ask('Reason, in English (or empty): ')) || null });
  }
  run = await wait(await call('POST', `/api/runs/${run.id}/continue`));
}
if (run.status !== 'Finished') stop(`The run did not finish: ${run.problem} Nothing was saved.`);

const details = [];
for (const index of run.steps.keys()) {
  const { input: given, output } = await call('GET', `/api/runs/${run.id}/steps/${index}`);
  details.push({ input: given, output });
}
const used = run.steps.filter((s) => s.tokens !== null);
if (!process.env.OUT && used.length > 0 && used.every((s) => s.tokens === 100)) stop('This looks like the fake model of the tests. Nothing was saved.');

const proposals = (await call('GET', '/api/proposals')).filter((p) => run.proposals.includes(p.id));
const now = new Date();
const recorded = [now.getFullYear(), now.getMonth() + 1, now.getDate()].map((n) => String(n).padStart(2, '0')).join('-');
const names = new Set([...run.report.issues.map((i) => i.entry), ...proposals.map((p) => p.entryId)]);
const entries = Object.fromEntries([...names].map((id) => [id, catalog.entries[id]]));
await writeFile(out, `${JSON.stringify({ recorded, notice: notice.text, form, run, details, proposals, entries }, null, 2)}\n`);
console.log(`\nSaved ${out}\n${run.steps.length} steps, ${used.reduce((sum, s) => sum + s.tokens, 0)} tokens (reading the notice not included), ${proposals.length} suggestions.`);
input.close();

async function wait(started) {
  let current = started;
  let seen = current.steps.length;
  while (current.status === 'Running') {
    await new Promise((resolve) => setTimeout(resolve, 1000));
    current = await call('GET', `/api/runs/${current.id}`);
    for (; seen < current.steps.length; seen++) console.log(`  ${current.steps[seen].by}: ${current.steps[seen].text}`);
  }
  return current;
}

async function call(method, path, body) {
  const headers = { Origin: new URL(site).origin, 'X-Csrf-Token': csrf, Cookie: cookie, ...(body && { 'Content-Type': 'application/json' }) };
  const response = await fetch(site + path, { method, headers, body: body && JSON.stringify(body) }).catch(() => stop(`No answer from ${site}. Start the server first.`));
  const set = response.headers.getSetCookie()[0];
  if (set) cookie = set.split(';')[0];
  const data = await response.json().catch(() => null);
  if (!response.ok) stop(`${method} ${path} answered ${response.status}: ${data?.problem ?? ''}`);
  return data;
}

function stop(message) {
  console.error(message);
  process.exit(1);
}
