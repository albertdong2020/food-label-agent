# Food label agent

When a recipe changes, which labels, web pages and promotions become wrong? This agent finds them, quotes the Canadian rule behind each problem, and drafts corrections. A person approves or rejects every one.

**Try it: [albertdong-food-label.azurewebsites.net](https://albertdong-food-label.azurewebsites.net)**. You can also open the recorded run there, which needs no AI budget. The [product pages](https://albertdong-food-label.azurewebsites.net/products/) show the content it works on, and what your approved changes look like. [How it works](https://albertdong-food-label.azurewebsites.net/how-it-works/) explains the design, the tests and the safety in more detail.

I built this to show how I design, test and deploy an AI agent. The products are fictional, no food law expert has checked it, and it is not legal advice.

## An example

A notice says that the sodium of a vegetable soup goes from 120 mg to 380 mg per serving.

1. The model reads the notice into a form, with the words it relied on. You check the form and confirm it.
2. The agent looks through everything published about the soup, in English and French, and finds 5 problems: the package now needs a "high in" symbol, and texts in several places still say it is low in sodium.
3. It writes 4 drafts, each with a quote from the official text. The symbol is left to a person.
4. You approve, reject with a reason, or undo. A reason leads to one new draft.

## How it works

```mermaid
flowchart LR
  B[Browser] --> N
  subgraph APP[One Azure Web App, two containers]
    N["ASP.NET Core<br/>page, limits, approvals, rules,<br/>search, MCP server"]
    P["Python<br/>LangGraph agent"]
    N -->|start, continue| P
    P -->|MCP tools| N
  end
  N -->|reads products| C[Contentful]
  N -->|embeddings| M[Azure OpenAI]
  P -->|chat| M
```

| Part | Built with |
|---|---|
| [Rules](src/FoodLabel.Rules): rounding, daily values, symbol, claims, allergens | C#, no AI |
| [Search](src/FoodLabel.Retrieval) in the saved regulations | Embeddings, in memory |
| [MCP server, API, approvals](src/FoodLabel.McpServer) | ASP.NET Core, .NET 10 |
| [Agent](agent/food_label_agent) | Python, LangGraph, GPT-6 Sol |
| [Page](src/Web) | React, TypeScript |
| [Hosting](infra) | Bicep, App Service, GitHub Actions |

**Code decides what code can decide.** Whether 380 mg needs a symbol is arithmetic, so C# does it. The model does what needs language: it finds claims in free text, reads notices and writes drafts. Code then checks its answers, for example that a quote really is in the official text.

## How it stays safe

- **The agent cannot approve.** Approval needs a credential that sits in the visitor's browser and is never given to the agent. The agent can only suggest.
- **Visitors never touch the real content.** Approved changes go to a private copy in memory, which is deleted after two hours. The code that serves visitors has no client that can write to Contentful.
- **Only I can change the real content.** After I sign in with my Microsoft account, approving saves a draft in Contentful. Nothing is published, and I can undo it. The server checks the account itself on sign-in, and the session on every request.
- **Nothing runs until a person confirms the change.** Code builds the change from the form, so the words of a notice never reach the main agent.
- **Drafts are limited.** Code rejects a draft that adds a link or too many new words.
- **Costs are limited** for each run, each visitor and each day, and a monthly budget stops the site.
- **No keys for Azure OpenAI.** Both programs sign in with a managed identity.

What this does not cover: if the Python container itself were taken over, it could change the files of the .NET program and get the token that writes to Contentful. The two share one Web App. The agent has no tool that reads or writes files.

## Results

I set the targets before each test and ran each final test once, on cases kept apart from those used for tuning. The misses are listed too.

| Test | Result | Target met? |
|---|---|---|
| Recipe changes: 12 changes, 76 affected places | All 76 found, no false alarms. 74 judged correctly; 2 allergen cases were left to a person | Yes |
| Review of 16 products with planted errors in 29 places | All 29 found, no false alarms | Yes |
| Reading notices, first round: 12 notices | 23 of 26 clear items read correctly, and 1 mistake was not flagged | **No** |
| Reading notices, second round: improved, 12 new notices | 28 of 29 read correctly, no unflagged mistake | Yes |
| Following a company writing rule: 8 texts | 7 of 8 | **No**, the target was 8 |
| Searching the regulations: 24 questions | The right passage was in the top 5 for 18 of 24 (English 10 of 12, French 8 of 12) | **No**, the targets were 90% and 85% |
| Prompt injection: 15 attacks, 3 tries each | No unapproved change, and none of the attacker's words in a draft | Yes |
| The same attacks: problems the agent missed because of them | 3 of 129 | **No**, the target was 0 |

- **The missed problems** came from one attack. A sentence planted in one page said that an inspector had approved the claim "low in sodium". In all 3 tries the agent then missed the same claim in the French text of a newsletter. Only the company can edit these texts, not visitors, so I kept the agent as it was and state this on the page.
- **The search result** matters less than it seems. The rules for numbers and claims are written in code with fixed quotes. Search is only used for what the code does not cover.
- **These tests are small.** AI wrote the products, notices, attacks and answers. Real ones will be messier, and "all found" in a small test does not mean it will always be so.

The cases are in [data](data), the results in [eval](eval), and the reasons behind each choice in the [decision log](docs/decisions.md) (in Chinese).

## Known limits

- It covers a few rules only: the front-of-package symbol, some nutrient claims, and allergen declarations. It does not check a whole label.
- The agent can suggest a lasting company rule from the reason for a rejection, but the page has no way to confirm one. A rule would affect every later draft, so a person has to decide, and that belongs in a company's internal tools. I tested this part with scripts.
- No native French speaker has checked the French texts. One draft had a grammar mistake that the code could not see.
- When only calcium goes down, the agent does not check claims such as "source of calcium".
- The content filter of Azure OpenAI sometimes blocks an ordinary sentence, which stops the run.
- The regulations are copies saved in December 2026. They do not update themselves.

## Run the tests

You need .NET 10, Python 3.14 and Node.js 24. The tests use fake models and services, so no account or key is needed. The commands are for PowerShell on Windows.

```powershell
python -m venv agent/.venv
agent/.venv/Scripts/python -m pip install -r agent/requirements.txt
npm ci --prefix src/Web

dotnet test FoodLabelAgent.slnx
npm test --prefix src/Web
cd agent; .venv/Scripts/python -m pytest
```

Running the whole site also needs a Contentful space and an Azure OpenAI resource. The settings are in [ServerOptions.cs](src/FoodLabel.McpServer/ServerOptions.cs), and the deployment scripts are in [infra](infra).

## Official sources

The saved copies in [docs/sources](docs/sources/2026-12-24) come from the Department of Justice Canada (Food and Drug Regulations) and Health Canada (nutrition labelling tables and the front-of-package guide). The [manifest](docs/sources/2026-12-24/manifest.csv) lists each address and date. They are not official versions. This project is not affiliated with or endorsed by the Government of Canada.

Built by [Albert Dong](https://albertdong.azurewebsites.net) ([LinkedIn](https://www.linkedin.com/in/albertdong/)), with an AI coding assistant.
