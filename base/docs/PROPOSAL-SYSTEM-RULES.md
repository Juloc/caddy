# Proposal: the base's rules for JulOS's system plan

Status: **accepted by the owner on 2026-12-01**, all four groups as written (decision 330). Each rule enters `docs/RULES.md` together with its code and its test, in the version that builds it (CLAUDE.md point 1); until then this page is the agreed text. The direction is the owner's, given in the JulOS chief chat on 2026-12-01 (JulOS `docs/SYSTEM-PLAN.md`, sections 2 and 12). This page words what changes in the base: the rules (`docs/RULES.md`), the contract with the hub (`docs/CONTRACT.md`) and the layout of an app (`docs/GUIDE.md`).

Each group says how it works, how it was done before, what is state of the art and why, and then the exact wording.

## A. Installing, updating and the shared database

**How it works.** The new `docker` app of JulOS installs an app from the owner's catalog, updates it, backs it up and can take it back to the last good state. Small apps put their database on one PostgreSQL server per machine; large apps keep their own.

**How it was done before.** Each app was its own stack (one container, one PostgreSQL), started by hand or by a container manager. Updates were done by hand, or by tools such as Watchtower that pull every new image blindly, with no backup and no way back. Tools that manage containers usually got the raw Docker socket, which is the same as root on the machine.

**State of the art, and why.**
- An update runs only after a backup. It is checked after it starts, and it goes back by itself when the check fails. Phones (A/B updates) and modern Linux systems (image-based updates) work this way, because an update that cannot be undone sooner or later locks somebody out.
- The Docker socket is never handed over raw. It sits behind a filter proxy that allows only the few calls the tool needs, so a hole in that tool is not root on the machine.
- Many databases share one server, each with its own user that can reach only its own database, and with limits on connections and on the time of a statement. Hosting providers do this, because one server needs far less memory than ten. The price is honest: one server is one point of failure. That is why each app keeps its own backup with a proven restore.

**Wording.**
- **OPS-01, a second shape (MUST).** An app installed by the hub's installer may run as its container alone with its volume `data`. Its database is then one database with one user on the shared PostgreSQL **of the same machine**, reached through `BASE_DB` and `BASE_DB_PASSWORD_FILE`. That user owns only its own database, can open no other, cannot create one, and has limits on connections and on the time of a statement. Which shape an app gets is chosen when it is installed: small apps share by default, large ones keep their own. An app installed alone is unchanged (the first shape). *Why:* many database servers on a small machine cost memory that many databases on one do not, and an app must not notice the difference. *Check:* the installer's template, and `RuleFileTests` for the first shape.
- **OPS-03, one more file (MUST).** Besides `BASE_DB`, `BASE_DB_PASSWORD_FILE` and `BASE_DATA`, an app installed by the hub reads a one-time link code from its data folder at its first start. It links itself with that code to the hub, then deletes the file. The file is never a key. *Why:* a fresh app joins the hub without anybody copying anything, and nothing secret stays on disk.
- **The contract, section 3 and "not now".** "The hub never updates, restarts or restores an app" becomes:
  - The hub's installer updates, restarts, backs up and restores **only apps it installed itself**, and only to a version of the owner's catalog, by exact image fingerprint.
  - Every update is preceded by a backup of that app and followed by a check. The way back to the last good version runs on the machine itself, so it also works when JulOS or the proxy was what changed. This holds for the core too.
  - A restore is made beside the live data, checked, and only then swapped in; never over it.
  - Container control lives only in the `docker` app, through a filter proxy of the Docker socket that allows only the calls it needs. It never lives in the web server or in another app.
  - An app the owner installed alone is never touched.
  - "No marketplace or catalogue" becomes "the owner's own catalog only". "No shared database" becomes "no database that two apps share": each app still has its own database and user.

## B. Tools: the AI may use the apps

**How it works.** A service an app marks as a tool can be called by the owner's AI (through the `ai` app's MCP door) as exactly the person it works for, with the same checks as a page. Reads just run. A write runs only when that person approved these exact values, or freed that tool for good.

**How it was done before.** An AI got an API key with all rights, or it clicked through the web pages like a person (screen scraping). Both give it far more than it needs. Text the AI reads (an email, a web page) can steer it ("prompt injection"), so a model with full rights can be talked into anything.

**State of the art, and why.** MCP (the Model Context Protocol, the common standard since 2024) gives a model a list of tools. Good practice has five parts:
- an allow-list, so nothing is a tool by accident;
- the least rights: the model acts as one person, never as an admin;
- a person approves each write and sees the exact values;
- a history of every call;
- a short list of main tools, because a model handed a hundred tools chooses badly.

**Wording.**
- **TOOL-01 (MUST)** A service of the areas User and Admin can be called through the tool door only when it carries `[Tool]`, an allow-list in the code, with the same check of the input, the caller and the permission as from a page. Every such service carries either `[Tool]` or `[NoTool]` with a reason, and `check-app.sh` reports one with neither. An app marks about ten tools as its main ones: only those are listed, and the others are found by search. *Why:* nothing reaches the AI by accident or is forgotten by accident, and a model handed too many tools chooses badly.
- **TOOL-02 (MUST)** A call through the tool door runs as exactly one person: the account a granted token belongs to, or the account linked to the person a statement of the hub names. It never runs as the app, the hub, or an administrator for somebody else. A person without an account in the app is "not found". *Why:* an AI must never see or change more than the person it works for.
- **TOOL-03 (MUST)** A write through the tool door runs only when the hub's statement says that this person approved this call with these values, or when that person freed that tool. A dangerous tool cannot be freed, and a critical one never runs through the tool door. A routine tool that names its undo may run in the mode "do it, tell the person, let them undo". A token marked read-only never writes. *Why:* text a model has read can steer it, so the person sees the exact values first.
- **TOOL-04 (MUST)** These are never a tool, whatever mark they carry: a service of the areas Public, Door or System; a service with a step-up; every service of the accounts; a service marked secret. *Why:* what opens the app or reaches beyond it must not be within reach of a model that can be steered.
- **TOOL-05 (MUST)** Every call through the tool door writes one line to the history: the person, the way in, the client, the tool and the result code. It never writes a value or an answer. *Why:* what an AI did in a person's name must be traceable, without storing that person's data a second time.
- **SVC-02 (MUST)** A service names its danger: none (a read), routine (a write, unless it says more), dangerous, or critical (which a step-up implies). Pages, the tool door, the hub and rules read it, and nothing asks for the danger a second time. *Why:* "how careful must one be" has one answer in one place.
- **SEC-07, a third way to be a person.** Today SEC-07 says that under an own door "the guard sets no identity" and "the session of a person and the key of a device never mix". Added:
  - The **tool door** is a third, named way to be a person, beside the session and a device's key.
  - A request there carries a token that a person granted, or the hub's statement naming the person.
  - The token is stored only as its hash, is never a cookie, and the session cookie is never read on that door.
  - The person's role is checked again inside every write (AUTH-12), as from a page.
  - A device key under an own door still never becomes a person.
- **I18N-01, one addition.** The descriptions of tools for a model are English only, in a file of their own (`Texts/tools.en.txt`). Everything a person sees stays in German and English with the same keys. *Why:* the description is for the model, not for a person, and a model reads English best.

## C. Events and rules (after the tools, as the owner said)

**How it works.** When something happens in an app ("a task was done"), the app says so as an event. JulOS's rules can react to it: a message, or a routine tool of another app.

**How it was done before.** Webhooks: the app calls another address right away, and if that fails, the event is lost. Or it calls before its own write is saved, and the event announces something that never happened.

**State of the art, and why.** The "transactional outbox": the event is written into the same transaction as the change. It goes out only after the commit, at least once, and it is never lost or untrue. It carries only an id: whoever wants the details asks the app, with that person's rights. The hub therefore never collects a copy of the apps' data.

**Wording.**
- **SVC-03 (MUST)** An event is said only inside a write and is stored in that write's transaction. It carries an id and no content, is delivered after the commit at least once, and is dropped after seven days. *Why:* an event for a write that failed is a lie, a lost event breaks whatever waited for it, and the hub must not collect a copy of the apps' data.
- **The contract, "not now":** "no event bus or webhook fan-out" becomes "events by SVC-03 only; a rule may start only routine tools, with a guard against loops".

## D. The layout of an app (the owner said it to the coordinator chat; it binds only with this yes)

**How it works.** The top folders are the layers: `Data/`, `Logic/`, `Service/`, `Pages/`, `Components/`, `Texts/`, `Migrations/`. Inside each layer, one folder per topic: `Service/Items/`, `Pages/Items/`. Two new top folders: `Integrations/` (code that talks to another system: the hub, another app, an outside service) and `Workers/` (background and timed jobs).

**How it was done before.** Either all files of a layer in one flat folder (unreadable at fifty files), or one folder per feature with all layers mixed inside (the rule "a page never writes SQL" can then no longer be checked by folder).

**State of the art, and why.** Layers on top keep the boundaries checkable by a script, and topics inside keep a large app navigable. Outside calls and background work get their own place, because they fail differently: a network breaks, and a job runs without a person.

**Wording (GUIDE and SVC-01).** An app's project has the layer folders on top, and a topic folder inside each where a layer has more than a few files. Code that talks to another system lives in `Integrations/`, and work without a request lives in `Workers/`. `check-app.sh` checks the layout. It **warns** at first, for apps that are half moved, and becomes an error with the next minor version of the base.

## What does not change

- The owner's rules for AI: allow-lists only, a history and an undo, and only the administrator configures it.
- CODE-01 to CODE-03 and CODE-06, DATA-03, the speed rules, "an app key never acts as a person", "nothing private in a message".
- The owner types every key and password himself.
- Every release, every rule text and anything public stay the owner's decision at that time.
