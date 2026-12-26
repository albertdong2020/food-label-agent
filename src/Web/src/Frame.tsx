import { useEffect, useState } from 'react';
import { home, linkedIn, sources } from './content';

const TOP = 80; // always shown this close to the top
const STEP = 6; // ignore the jitter of touchpads and touch screens

/** False while the visitor scrolls down, true again as soon as they scroll up. Same as on albertdong.azurewebsites.net. */
function useShownOnScrollUp() {
  const [shown, setShown] = useState(true);
  useEffect(() => {
    let last = window.scrollY;
    const onScroll = () => {
      // Phones bounce past both ends of the page; that is not the visitor changing direction.
      const end = document.documentElement.scrollHeight - window.innerHeight;
      const y = Math.min(Math.max(window.scrollY, 0), Math.max(end, 0));
      if (y <= TOP) setShown(true);
      else if (Math.abs(y - last) < STEP) return;
      else setShown(y < last);
      last = y;
    };
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => window.removeEventListener('scroll', onScroll);
  }, []);
  return [shown, setShown] as const;
}

export function Header() {
  const [shown, setShown] = useShownOnScrollUp();
  return (
    <>
      <a className="skip" href="#main">Skip to content</a>
      {/* Tabbing into the menu brings it back, so the focus is never on something off screen. */}
      <header className={shown ? 'top' : 'top away'} onFocus={() => setShown(true)}>
        <nav className="wrap" aria-label="Main">
          <a className="name" href="/">Food label agent</a>
          <span className="links"><a href="/products/">Products</a><a href={home}>Albert Dong</a></span>
        </nav>
      </header>
    </>
  );
}

export function Footer({ signIn = false }: { signIn?: boolean }) {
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
            <li>The agent can also suggest a lasting company rule from the reason you give for rejecting a draft. This demo has no way to confirm one: a rule would affect every later draft, so a person has to decide, and that belongs in a company’s internal tools. I tested this part with scripts instead: 7 of 8 drafts followed their rule.</li>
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
        <p className="wide"><a href="/privacy/">Privacy</a> <a href={linkedIn} target="_blank" rel="noopener noreferrer">Contact me on LinkedIn</a> {signIn && <a href="/owner/sign-in">Owner sign-in</a>}</p>
      </div>
    </footer>
  );
}
