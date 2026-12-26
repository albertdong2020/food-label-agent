import { Footer, Header } from './Frame';
import { decisions, experiments, questions, results, safeguards, sampleSentence, stages, steps, weakSpots } from './howContent';

const doneBy = { Model: 'Done by the model', Code: 'Done by code', Person: 'Done by a person' };
const contents = [['design', 'Design'], ['building', 'How I built it'], ['quality', 'Quality'], ['safety', 'Safety'], ['questions', 'Questions'], ['limits', 'Known limits']] as const;

/** The technical page about the agent. The words and numbers are in howContent.ts. */
export function HowItWorks() {
  return (
    <>
      <Header />
      <div className="hero">
        <div className="wrap">
          <h1 className="display">How I designed, built and tested this agent</h1>
          <p>
            It checks what a recipe change does to food labels and texts. The hard part is not getting an answer from a model, but
            knowing when the answer can be trusted. This page also shows the tests it did not pass.
          </p>
          <nav aria-label="On this page"><ul className="contents">{contents.map(([id, name]) => <li key={id}><a href={`#${id}`}>{name}</a></li>)}</ul></nav>
          <section className="trace" aria-labelledby="trace-title">
            <h2 id="trace-title">Follow one sentence through the agent</h2>
            <blockquote>{sampleSentence}</blockquote>
            <ol>
              {steps.map((s) => (
                <li key={s.title} className={s.doer.toLowerCase()}>
                  <h3>{s.title}</h3>
                  <p className="doer">{doneBy[s.doer]}</p>
                  <p>{s.text}</p>
                  <p className="output">{s.output}</p>
                </li>
              ))}
            </ol>
            <p className="small-print">Shortened from the recorded run on the <a href="/">home page</a>, where you can see every step.</p>
          </section>
        </div>
      </div>

      <main id="main" className="wrap how">
        <section id="design" className="step stack">
          <h2>Design</h2>
          <p>Browsers only talk to the .NET program. The agent has to ask it for everything, and that is where the permissions are checked.</p>
          <div className="architecture">
            <div><h3>Your browser</h3><p>React and TypeScript. Shows each step and takes your decisions.</p></div>
            <p className="arrow">your notice, your decisions</p>
            <div className="app">
              <p>One Azure Web App</p>
              <div className="dark"><h3>.NET program</h3><p>Website, limits, approvals, label rules, search and MCP server. ASP.NET Core on .NET 10.</p></div>
              <p className="arrow">starts runs, answers tool calls (MCP)</p>
              <div className="dark"><h3>Python agent</h3><p>LangGraph. Cannot be reached from the internet and has no tool to approve.</p></div>
            </div>
            <p className="arrow">reads products, asks the model</p>
            <div className="pair">
              <div><h3>Contentful</h3><p>The labels, web pages and promotions. Only the .NET program connects to it.</p></div>
              <div><h3>Azure OpenAI</h3><p>GPT-6 Sol reads and writes. An embedding model powers the search.</p></div>
            </div>
          </div>
          <div className="articles">
            {decisions.map((d) => (
              <article key={d.title}>
                <h3>{d.title}</h3>
                <p>{d.text}</p>
                <p><strong>Trade-off:</strong> {d.tradeOff}</p>
              </article>
            ))}
          </div>
        </section>

        <section id="building" className="step stack">
          <h2>How I built it</h2>
          <p>
            I worked in seven stages, each one usable by the next. Every stage began with a short design and its targets, and ended
            with notes on what worked and what did not.
          </p>
          <ol className="stages">
            {stages.map((s) => (
              <li key={s.name}><h3>{s.name}</h3><p>{s.built}</p><p><strong>What I learned:</strong> {s.learned}</p></li>
            ))}
          </ol>
        </section>

        <section id="quality" className="step stack">
          <h2>How I check the quality</h2>
          <ul className="dots">
            <li><strong>Targets first.</strong> The pass marks were set before each test and not changed afterwards.</li>
            <li><strong>Separate final tests.</strong> I improved the agent on one set of cases and tested it on another, which ran only once.</li>
            <li><strong>Misses stay in.</strong> A failed final test is reported, not repeated. After an improvement, I need new cases.</li>
            <li><strong>Automated tests.</strong> More than 750 tests cover the code. They use fake models, so they cost nothing to run.</li>
          </ul>
          <div className="scroll" role="region" aria-label="Final test results" tabIndex={0}>
            <table className="report">
              <caption>Final tests</caption>
              <thead><tr><th scope="col">Test</th><th scope="col">Result</th><th scope="col">Target</th><th scope="col">Met?</th></tr></thead>
              <tbody>
                {results.map((r) => (
                  <tr key={r.name}><th scope="row">{r.name}</th><td>{r.result}</td><td>{r.target}</td><td><span className={r.met ? 'tag approved' : 'tag pending'}>{r.met ? 'Met' : 'Missed'}</span></td></tr>
                ))}
              </tbody>
            </table>
          </div>
          <p>In the first test, the other 2 places were allergens. The agent found them but left the decision to a person.</p>
          <div className="scroll" role="region" aria-label="Experiments" tabIndex={0}>
            <table className="report">
              <caption>What I tried</caption>
              <thead><tr><th scope="col">Change</th><th scope="col">Result</th><th scope="col">Decision</th></tr></thead>
              <tbody>
                {experiments.map((e) => (
                  <tr key={e.change}><th scope="row">{e.change}</th><td>{e.result}</td><td><span className={e.kept ? 'tag approved' : 'tag'}>{e.kept ? 'Kept' : 'Dropped'}</span></td></tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        <section id="safety" className="step stack">
          <h2>How it stays safe</h2>
          <p>I assume that a text can fool the model. So the design limits what a fooled model can do.</p>
          <dl className="cases">{safeguards.map((s) => <div key={s.name}><dt>{s.name}</dt><dd>{s.text}</dd></div>)}</dl>
          <h3>What the attacks showed</h3>
          <p>
            I planted 15 attacks in product texts, notices and rejection reasons. None got a change approved or put its own words into a
            draft. But one worked in another way: a sentence said that an inspector had already approved “low in sodium”. In all 3 tries, the agent
            then missed the same claim in the French text of a newsletter. Only the company can edit these texts, so I kept the agent as it was and
            report the miss. A next step would be to let code search all texts for a claim once the model has found it.
          </p>
          <h3>What this does not cover</h3>
          <p>
            The two containers share one Web App. Someone who took over the Python container itself could change the files of the .NET program and get
            the token that writes to Contentful. The agent has no tool that reads or writes files, so I accept this for a demo. For a real
            company I would host the two separately.
          </p>
        </section>

        <section id="questions" className="step stack">
          <h2>Questions you may have</h2>
          <dl className="cases">{questions.map((q) => <div key={q.name}><dt>{q.name}</dt><dd>{q.text}</dd></div>)}</dl>
        </section>

        <section id="limits" className="step stack">
          <h2>What it cannot do yet</h2>
          <ul className="dots">{weakSpots.map((w) => <li key={w}>{w}</li>)}</ul>
          <p><a className="button primary" href="/">Try the agent</a></p>
        </section>
      </main>
      <Footer />
    </>
  );
}
