import { linkedIn } from './content';
import { Footer, Header } from './Frame';

/** Change this page when the site starts to keep, send or log anything else. */
export function PrivacyNote() {
  return (
    <>
      <Header />
      <main id="main" className="wrap privacy">
        <h1 className="display">Privacy</h1>
        <p>This demo has no accounts and no advertising. Please do not enter personal or confidential information.</p>
        <h2>What you enter</h2>
        <p>
          The notice you write, and any reason you give for rejecting a draft, are sent to Azure OpenAI, a Microsoft service
          that may process them outside Canada. I do not save the text of the notice. What the agent quotes from it is shown on your
          page. Your runs, drafts and reasons stay in the memory and temporary storage of the server and are deleted after about two hours.
        </p>
        <p>
          Microsoft checks the use of its AI service for abuse and may store some text for a time to do so. Microsoft says that
          it does not use the text to train its models. You can read more
          in <a href="https://learn.microsoft.com/en-us/azure/foundry/responsible-ai/openai/data-privacy" target="_blank" rel="noopener noreferrer">Microsoft’s data privacy page</a>.
        </p>
        <h2>Cookie</h2>
        <p>
          When you have a notice read or start a run, the site sets one cookie. It only connects your browser with your own runs and ends
          after two hours. Your browser also keeps the change you confirmed until you close the tab, so that you can run it again.
          The owner sign-in is only for me and sets cookies of its own.
        </p>
        <h2>Your IP address</h2>
        <p>The server uses your IP address to limit how often one visitor can start the agent. It keeps the address in memory for about ten minutes and does not write it to its own logs.</p>
        <h2>Hosting and logs</h2>
        <p>
          The site runs on Microsoft Azure, which handles your IP address to deliver the pages. The server keeps technical logs for up to seven days:
          when runs start and stop, for which product, and what went wrong. An error report may contain a short piece of the text that caused it.
        </p>
        <h2>Questions</h2>
        <p>Please <a href={linkedIn} target="_blank" rel="noopener noreferrer">message me on LinkedIn</a>.</p>
        <p className="note">Last updated December 26, 2026.</p>
      </main>
      <Footer />
    </>
  );
}
