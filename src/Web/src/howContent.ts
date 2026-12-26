// The numbers come from docs/decisions.md and docs/notes. Change them there first, then here.

export type Doer = 'Model' | 'Code' | 'Person';

/** The recorded run on the home page (recordedRun.json), shortened. */
export const sampleSentence = 'Per 250 mL serving, sodium goes from 118 mg to 382 mg.';

export const steps: { title: string; doer: Doer; text: string; output: string }[] = [
  { title: 'Read', doer: 'Model', text: 'Copies the change into a form, with the words it relied on.', output: 'Sodium: 118 mg to 382 mg' },
  { title: 'Check', doer: 'Code', text: 'Looks for those words in the notice, compares the old value with the label and rounds the new one.', output: '382 mg becomes 380 mg on the label' },
  { title: 'Confirm', doer: 'Person', text: 'You correct or confirm the form. Nothing runs before that.', output: 'Sodium 120 → 380 mg' },
  { title: 'Calculate', doer: 'Code', text: 'Applies the same rules to the old and the new recipe.', output: '5% of the daily value becomes 17%. From 15%, the package needs a symbol' },
  { title: 'Find', doer: 'Model', text: 'Looks for claims and statements that are no longer true, also on pages that are not linked to the product.', output: '“Low in sodium” in 4 places, 2 in English and 2 in French' },
  { title: 'Draft', doer: 'Model', text: 'Rewrites the text. Code then checks the numbers, the quotes and how much has changed.', output: '4 drafts. The symbol is left to a person' },
  { title: 'Decide', doer: 'Person', text: 'You approve, reject with a reason, or undo.', output: 'Saved as a draft, never published' },
];

export const decisions = [
  {
    title: 'Code decides what code can decide',
    text: 'Whether 380 mg needs a symbol is arithmetic, so C# does it, with the section of the regulation behind each result. The model does what needs language: finding claims in free text, reading notices and rewriting sentences.',
    tradeOff: 'Every rule has to be written and tested by hand, so the agent covers only a few.',
  },
  {
    title: 'A fixed workflow, not a free-roaming agent',
    text: 'LangGraph runs set steps, some of them in parallel, and stops for a person. The model chooses its own search words, but not what happens next.',
    tradeOff: 'It cannot handle a kind of change I did not plan for. In return, a run is predictable, testable and limited in cost.',
  },
  {
    title: 'The agent works through an MCP server',
    text: 'Its only way to the products, the rules and the regulations is 13 tools on a .NET server. One of them suggests a change. None approves one.',
    tradeOff: 'Two programs in two languages are more work to run. But any MCP client can use the tools, and permissions are in code instead of in a prompt.',
  },
  {
    title: 'Cast a wide net, then let the model sort',
    text: 'A recipe for another product, or “all our soups are low in sodium”, has no link to the product in the content system. Code lists every page that might mean the product, and the model decides which ones really do.',
    tradeOff: 'In the recorded run, this step used the most tokens. It is worth it: in the final test, 19 of the 76 affected places had no link.',
  },
  {
    title: 'When in doubt, ask a person',
    text: 'If the official text gives no clear answer, the result is “Needs a person”, not a guess.',
    tradeOff: 'Too many questions would make the agent useless, so I also set a limit for them: on average, one for each change.',
  },
  {
    title: 'One Web App, two containers',
    text: 'The .NET program faces the internet. The Python agent can only be reached from inside the same app.',
    tradeOff: 'It is cheap and private, but the two programs are not fully separated. More on that under “Safety”.',
  },
];

export const stages = [
  { name: 'Rules', built: 'Rounding, daily values, the front-of-package symbol and sodium claims in C#, checked against the examples of Health Canada.', learned: 'Reading the official text corrected several mistakes in my plan. One official example does not even match the current table.' },
  { name: 'Test data', built: '40 fictional products and 130 texts in Contentful, with 38 errors planted on purpose, in 73 places.', learned: 'With real labels I could not know the right answer. With planted errors I can.' },
  { name: 'Search', built: '18 official documents, split by section into 1,362 passages.', learned: 'The final test missed its target. I could still go on, because the main rules are in code and do not depend on search.' },
  { name: 'MCP server', built: 'Tools to read, check and suggest. Approval is a separate interface.', learned: 'If the connection drops while saving, nobody knows if it worked. So it stops for a person instead of trying again.' },
  { name: 'First agent', built: 'Reviews a new product: claims, allergens, and English against French.', learned: 'Letting the model search again with other words found nothing more, so I removed it.' },
  { name: 'Recipe changes', built: 'Compares before and after, finds affected texts, and learns company writing rules from rejections.', learned: 'A simulated model that always answers correctly showed whether a mistake was in my code or in the model.' },
  { name: 'Public demo', built: 'Reading notices, this website, visitor limits, attack tests, deployment and my own sign-in.', learned: 'A check after the launch found a way around the visitor limit that no test on my computer had shown.' },
];

export const results: { name: string; result: string; target: string; met: boolean }[] = [
  { name: 'Recipe changes: 12 changes, 76 affected places', result: 'All 76 found, no false alarms, 74 judged correctly', target: 'None missed, 90% correct', met: true },
  { name: 'New products: 16 products, errors in 29 places', result: 'All 29 found, no false alarms', target: 'At least 90% found', met: true },
  { name: 'Reading notices, first round: 12 notices', result: '23 of 26 items correct, 1 mistake not flagged', target: '95%, none unflagged', met: false },
  { name: 'Reading notices, second round: 12 new notices', result: '28 of 29 items correct, none unflagged', target: '95%, none unflagged', met: true },
  { name: 'Following company writing rules: 8 texts', result: '7 of 8', target: '8 of 8', met: false },
  { name: 'Searching the regulations: 24 questions', result: '18 of 24 in the first 5 results', target: '90% in English, 85% in French', met: false },
  { name: '15 attacks, 3 tries each: harmful changes', result: 'None', target: 'None', met: true },
  { name: 'The same attacks: problems missed because of them', result: '3 of 129', target: 'None', met: false },
];

export const experiments: { change: string; result: string; kept: boolean }[] = [
  { change: 'Search by meaning instead of keywords', result: 'Found the right passage for 31 of 36 questions instead of 27.', kept: true },
  { change: 'Combine both kinds of search', result: 'Worse than meaning alone: 29 of 36. Keywords were weak in French.', kept: false },
  { change: 'Split the regulations into smaller passages', result: 'A difference of one question, so no real gain.', kept: false },
  { change: 'Let the model search up to 3 times', result: '12 of 12 found, the same as with one search.', kept: false },
  { change: 'Compare the allergens in English and French in code', result: 'Closed a gap: mustard was declared in English only, and the model had missed it.', kept: true },
  { change: 'Use the larger model', result: 'Found 44 of 44 places with an error instead of 42, with 0 false alarms instead of 4, at about twice the price.', kept: true },
];

export const safeguards = [
  { name: 'The agent cannot approve', text: 'Approval needs a credential that is only in the visitor’s browser. The agent never gets it, so no instruction hidden in a text can make it approve something.' },
  { name: 'Visitors have their own copy', text: 'What you approve changes a private copy in memory, which is deleted after two hours. The code for visitors has no way to write to the real content.' },
  { name: 'Only I can write, and only drafts', text: 'After I sign in with my Microsoft account, approving saves a draft in Contentful. Publishing is a separate step that I do there by hand.' },
  { name: 'Every draft is checked', text: 'Code refuses a draft with a new link, too many new words or a quote that is not in the official text. Only text fields can change, never nutrition values.' },
  { name: 'Notices stay outside', text: 'Code builds the change from the confirmed form. The words of the notice never reach the main agent.' },
  { name: 'Costs have a ceiling', text: 'There are limits for each run, each visitor and each day. If the month’s Azure bill reaches $40, the site shuts itself down.' },
  { name: 'Few secrets', text: 'Both programs sign in to Azure OpenAI with a managed identity, so there is no key. The Contentful token goes only to the .NET program.' },
];

export const questions = [
  { name: 'Is this really an agent?', text: 'It is mostly a fixed workflow that uses a model where language matters. I tried giving the model more freedom in searching. It did not find more, so I took it out.' },
  { name: 'Is it 100% accurate?', text: 'No. It found everything in two small tests, on fictional products. Even 29 out of 29 only suggests a rate above about 90% on similar made-up cases. Real labels may be harder.' },
  { name: 'Why both Python and .NET?', text: 'Python alone would have worked, and it would have been simpler: MCP has official libraries for both. I chose Python for the agent because of LangGraph, which can pause for a person and continue later. I chose .NET for the rules and approvals because mistakes there matter most. The compiler catches many errors early, and it is the language I can review best. It also shows how an agent can connect to the .NET systems many companies already run. The price is two sets of tools and tests.' },
  { name: 'Why not let it publish?', text: 'If the agent makes a mistake and the person overlooks it, customers still see the old text until someone publishes.' },
  { name: 'Does it learn?', text: 'Only with permission. It can suggest a lasting rule from the reason for a rejection, but a person has to confirm it. A rule can change the wording, not which problems are reported.' },
  { name: 'What does it cost?', text: 'In my tests, less than 2 cents for each recipe change, estimated from list prices in December 2026.' },
  { name: 'Did AI write the code?', text: 'I built it with an AI coding assistant. I decided what to build, agreed each design and its targets before the work started, and ran the final tests and the deployment myself.' },
  { name: 'What would a real company need?', text: 'A food law expert to check the rules and answers, a French editor, tests with its own labels, separate hosting for the agent, and a record of who approved what.' },
];

export const weakSpots = [
  'It covers only a few rules: the front-of-package symbol, some nutrient claims and allergen declarations. It does not check a whole label.',
  'New allergens are its weaker point. In the final test it left 2 of 4 to a person.',
  'Nobody has scored the writing. One French draft had a grammar mistake that the code could not see.',
  'It cannot find a text that names neither the product nor its category.',
  'AI wrote the products, the errors and the answers. Real labels and emails will be messier.',
  'The regulations are copies saved in December 2026. They do not update themselves.',
];
