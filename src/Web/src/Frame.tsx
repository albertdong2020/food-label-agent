import { home, linkedIn, sources } from './content';

export function Header() {
  return (
    <>
      <a className="skip" href="#main">Skip to content</a>
      <header className="top">
        <nav className="wrap" aria-label="Main">
          <a className="name" href="/">Food label agent</a>
          <span className="links"><a href="/products/">Products</a><a href={home}>Albert Dong</a></span>
        </nav>
      </header>
    </>
  );
}

export function Footer() {
  return (
    <footer>
      <div className="wrap columns">
        <section>
          <h2>What to know</h2>
          <ul className="dots">
            <li>This is a demonstration, not legal advice. No food law expert has checked the rules or the results.</li>
            <li>The products and notices are fictional. No native French speaker has checked the French texts.</li>
            <li>AI can make mistakes. Finding the allergens of a new ingredient is one of its weaker points: in testing it left 2 of 4 to a person.</li>
            <li>Instructions planted in the text it reads can still mislead it. I tested 15 such attacks. None got a change approved or put its own words into a draft, but one made the agent miss an outdated claim in another text, in all 3 tries.</li>
            <li>Approving changes only your own copy, which is deleted after two hours.</li>
          </ul>
        </section>
        <section>
          <h2>Limits</h2>
          <ul className="dots">
            <li>In 10 minutes, one visitor can have 5 notices read and start 3 runs.</li>
            <li>The agent works on 2 runs at a time, for all visitors together.</li>
            <li>All visitors share a daily budget. It resets at midnight UTC. When it is used up, you can still see the recorded run.</li>
          </ul>
        </section>
        <section className="wide">
          <h2>Official sources</h2>
          <ul className="dots">
            {sources.map((s) => <li key={s.url}><a href={s.url} target="_blank" rel="noopener noreferrer">{s.title}</a>, {s.by}</li>)}
          </ul>
          <p>The agent uses copies saved in December 2026, in English and French. They are not official versions and may be out of date. This site is not affiliated with or endorsed by the Government of Canada.</p>
        </section>
        <p className="wide"><a href="/privacy/">Privacy</a> <a href={linkedIn} target="_blank" rel="noopener noreferrer">Contact me on LinkedIn</a></p>
      </div>
    </footer>
  );
}
