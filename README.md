# Citraia - Local AI Agent for Lemonade

### When life gives you Lemonade, put it to work.

#### A local, living AI agent for Lemonade Server - all the zest, none of the cloud.

A local-first AI assistant backed by a locally-running [Lemonade Server](https://lemonade-server.ai/) - everything runs on your own machine, including the model itself. It was written in **three .NET editions** plus a separate Python edition. Two of the .NET editions are now archived (see [Project status](#project-status)):

| Edition | Folder | Stack | Runs on | Status |
|---|---|---|---|---|
| **Blazor** | `Citraia_Blazor\` | C#, Blazor Server, .NET 10 | Any OS - the app runs as a small web server and you use it in a browser | Maintained |
| **Python** | [`Citraia`](https://github.com/PCAssistSoftware/Citraia) (own repo) | Python 3.12+, NiceGUI (plus a terminal chat) | Any OS - the app runs as a small web server and you use it in a browser | Main edition |
| **WPF** | `Citraia_WPF\` | VB.NET, WPF, .NET 10 | Windows | **Archived** |
| **Avalonia** | `Citraia_Avalonia\` | C#, Avalonia 12, .NET 10 | Windows, Linux, macOS (native desktop app) | **Archived** |

This was built as a learning exercise and proof of concept - a way to explore agentic AI app design (tool calling, memory, context management, RAG) hands-on, not a polished commercial product. The WPF app came first; the Avalonia and Blazor editions were then ported from it, stage by stage, to see how the same design carries across UI frameworks and operating systems.

I then decided to create a Python version as everything I read tells me that is the better route to take when programming for AI tools, and it was an area I wanted to learn about.

**Citraia was called Lemon Rind until December 2026.** Existing data carries over: the first time an edition starts, it renames its old `lemonrind.db` to `citraia.db`, memory packs exported under the old name still import, and old automatic backups are pruned along with new ones. The edition folders, project files and solution files now use the new name (for example `Citraia_Blazor\CitraiaBlazor.csproj` and `Citraia.slnx`).

## Project status

Keeping four editions in step is not practical, so from November 2026 only two are developed:

- **Python** is the main edition. New features arrive there first.
- **Blazor** is kept as the .NET edition, to keep up with Microsoft's AI libraries. It gets fixes when a Lemonade release changes something, and new features when they are worth bringing across, so it will not always match the Python edition.
- **WPF** and **Avalonia** are **archived**: no longer developed, and not tested against new Lemonade releases. Their code stays here for reference and still builds, but a future Lemonade may change something they rely on.

The feature lists below describe the editions as they were when WPF and Avalonia were archived; newer features are in the Blazor and Python editions only. The exceptions, which the Avalonia edition also has, are the avatar, slash commands, saved prompts, memory packs, the Memory module's remember and recall tools, and knowledge base folder updates and document summaries.

## Requirements

- A running [Lemonade Server](https://lemonade-server.ai/) instance (local or on your network), with at least one chat model downloaded
- **WPF**: Windows and the .NET 10 runtime
- **Avalonia / Blazor**: the .NET 10 SDK to build and run from source (or the runtime to run a published build) on Windows, Linux or macOS
- **Avalonia on Linux**: the WebKitGTK libraries for the avatar (on Ubuntu or Debian: `sudo apt install libgtk-3-0 libwebkit2gtk-4.1-0 libsoup-3.0-0`). Windows uses WebView2, which comes with Windows 11; macOS uses its own WebKit.
- Optional, per module you want to use: a web search/read engine (self-hosted [SearXNG](https://docs.searxng.org/), or an API key for Exa, Context.dev, Tavily or Firecrawl), an MCP server (e.g. Postmark for email - needs Node.js for `npx`-based servers)

## The three editions

Everything below under "Core chat experience" to "Data & security" applies to **all three** unless noted. The solution file `Citraia.slnx` opens all three projects together in Visual Studio; `Citraia.CrossPlatform.slnx` holds just Avalonia and Blazor, for building on Linux or macOS (the WPF project is Windows-only).

### WPF (`Citraia_WPF`) - archived

**Archived: no longer developed** (see [Project status](#project-status)).

The original and the behavioural reference for the other two. Open `Citraia.slnx` in Visual Studio, or:

```
dotnet run --project Citraia_WPF/Citraia.vbproj
```

### Avalonia (`Citraia_Avalonia`) - cross-platform desktop, archived

**Archived: no longer developed** (see [Project status](#project-status)).

The same app as a native desktop application on Windows, Linux and macOS, from one C# codebase. It additionally has:

- A light/dark theme (follows the system, or choose in Settings -> Interface)
- Resizable side panes (their widths are remembered), vector icons, relative times in the chat list
- A log viewer with severity/text filtering, pause and copy
- The same animated avatar as the Blazor edition, shown in a built-in web view. Choose a lemon (Citron, the default, Agent Zest, Mr Peel, Inspector Rind, Lemotron or Lemi) or a cat (Genie, Jess or Sid), a solid or wireframe look, and whether it sits at the top of the chat list or the stats panel, in Settings -> Interface.

```
dotnet run --project Citraia_Avalonia/CitraiaAvalonia.csproj
```

To run it on Linux without installing the SDK there, publish a self-contained build on any machine and copy the folder across (the executable bit does not survive a Windows-to-Linux copy, so `chmod +x` the binary):

```
dotnet publish Citraia_Avalonia/CitraiaAvalonia.csproj -c Debug -r linux-x64 --self-contained
```

### Blazor (`Citraia_Blazor`) - runs in a browser

The same app as a Blazor Server web app: start it, then open it in any browser - handy for a Linux box or a headless server. It has the same theme, resizable panes, icons and log-viewer controls as the Avalonia edition (theme and pane widths are remembered per browser), and on a narrow window or phone the chat list and stats panel turn into slide-in drawers.

It also has an animated holographic avatar that shows what the assistant is doing: listening while you type or dictate (it follows how loud you are), thinking (also while a scheduled job runs), speaking as the reply arrives, and asleep when no model is loaded. Choose a lemon (Citron, the default, Agent Zest, Mr Peel, Inspector Rind, Lemotron or Lemi) or a cat (Genie, Jess or Sid), drawn solid (fading to a wireframe while it sleeps) or as a wireframe, and whether it sits at the top of the chat list or the stats panel, in Settings -> Interface.

```
cd Citraia_Blazor
dotnet run --urls http://localhost:5031
```

then browse to `http://localhost:5031`. To use the microphone from another computer, add `--https` (`dotnet run --urls http://0.0.0.0:5031 --https`, then browse to `https://name:5031`): the app makes its own certificate the first time (for this computer's name and network addresses, plus any `--https-name NAME`) and keeps it in the data folder, in a `tls` folder. A browser only allows the microphone on `https://` or `localhost`. Because nothing vouches for a certificate the app made itself, each browser shows a "not secure" warning the first time: choose Advanced, then continue to the page. Plain `http://` stops working on that port once `--https` is on. **There is no login**, so only bind it to your own machine or a network you trust (see the note in the Blazor project's own notes about adding authentication before exposing it more widely). `dotnet publish -c Debug` writes a ready-to-copy folder (`bin\Debug\publish\`) that needs only the .NET 10 ASP.NET Core runtime on the target machine: run `dotnet CitraiaBlazor.dll --urls ...` from inside it.

> **Build note (Avalonia and Blazor):** they use `SixLabors.ImageSharp` 4.x, which needs a licence file for **Release** builds (Debug builds work and just print a warning). See [Six Labors' licensing](https://sixlabors.com/pricing/) if you want Release builds.

## Core chat experience

- Streaming replies, with a collapsible "thinking" panel for models that return separate reasoning content
- Type while the assistant is working - press Enter and your message waits in a queue; if the assistant is using tools it is given the message at its next step, otherwise it is sent as soon as the reply ends
- Interrupt (Blazor and Avalonia) - when you have typed (or queued) a message while a reply is running, a lightning-bolt button appears beside Stop. It stops the reply, keeps what was already written (marked as interrupted) and sends your message straight away, telling the model that it arrived while it was still working and what the tools it had already run returned
- A reply cut off at the longest-reply limit (Settings -> Assistant) gets a Continue button that asks the model to carry on from where it stopped
- Model selector grouped by capability (Chat / Image / Embedding / Other), read live from Lemonade
- Model details panel - capabilities, context window, size, backend, whether the model fits in memory, and the real launch arguments for the loaded model
- Health indicator for whether Lemonade is reachable, with auto-reconnect
- Live Lemonade log viewer, streaming the server's own logs in real time
- Per-turn and per-session stats - tokens in/out, tokens/sec, time-to-first-token, running context-usage bar - plus a Lemonade server card showing how busy the server is (processor, graphics and memory)
- Usage screen - tokens and speed over time, average reply times, per model and per tool, from every request the app has saved
- Reply time - how long each reply took (tools included) in the Stats panel's Last reply card, with an Active time total for the chat, and the average per model on the usage screen
- Real tool-call outcomes shown as a genuine success/fail per call, with the actual error on hover if it failed
- Image analysis - attach an image to a vision-capable model
- Date dividers with hover timestamps; hover over a tool badge to see when its calls ran (to the second)
- A round scroll-to-bottom button appears over a long chat when you have scrolled up, and takes you back to the newest message
- System prompt viewer - see exactly what's currently sitting at the front of the model's context for the open chat
- Turn context viewer - see the volatile per-turn content (time-awareness, relevant memories/knowledge) that would be added if you hit Send right now
- Time-awareness - the model always knows the real current date/time, refreshed every turn
- Slash commands (Blazor and Avalonia) - type `/` in the message box for `/help`, `/status`, `/models`, `/model <name>`, `/tools`, `/memories`, `/remember <fact>`, `/forget <number>` and `/new`. They are answered by the app at once and never sent to the model, so they cost nothing and work with no model loaded; start a message with `//` to send one that really begins with a slash
- Read aloud (Blazor) - a Read button on every answer speaks it with a text-to-speech model on your own Lemonade Server (Kokoro, `kokoro-v1`), and **Read every reply aloud** in Settings -> Speech speaks each reply as it arrives, starting with the first sentence while the model is still writing. Code blocks, tables and web addresses are skipped, and dates, money, page ranges, abbreviations and symbols are said the way people say them ("16 December 2026", "3 dollars and 50 cents", "for example"). A Pause button holds the voice where it is and carries on from there. The avatar's mouth follows the voice itself and goes still when it ends. Twenty-seven American and British English voices (Heart is the default), a speed setting, a pitch setting (a few semitones up gives a smaller, lighter voice, at the same speed), a pause between sentences and a longer one after each paragraph, list item or heading, and a **Try this voice** button says a short sample with what is in the form, before you save.
- Dictation (Blazor) - a microphone button beside the message box: press it, speak, press it again, and the words are added to the message box to correct before sending. The browser records and your own Lemonade Server turns it into text with a speech-to-text model such as Whisper (model and language in Settings -> Speech); nothing goes to any other service. Browsers only allow the microphone on `https://` or `localhost`, so from another computer over plain `http://server:port` the button explains this and the ways round it: forward the port over SSH, serve the app over https, or tell that browser to trust the address (Chrome: `chrome://flags/#unsafely-treat-insecure-origin-as-secure`, Edge: `edge://flags/#unsafely-treat-insecure-origin-as-secure`; add the address you open the app with, for example `http://server:5031`, set the flag to Enabled and relaunch). The flag is insecure by design, so use it only on your own network. Switch on **Live dictation** in Settings -> Speech and the words appear as you speak instead, as a draft that settles into each sentence at every pause (it uses a model Lemonade labels for live transcription: Whisper, or the Moonshine streaming models built for it)
- Saved prompts (Blazor and Avalonia) - reusable messages for any chat, chosen from a bookmark button beside the message box (with a search box) or typed as `/name`. The text goes into the message box to check before sending, or is sent at once if you set it so; `{{name}}` and `{{name:default}}` mark what is filled in each time, and what you type after `/name` fills the first one that is needed. Six starters to begin with (summarise, explain, review, reply, proofread, actions), managed in Settings > Saved prompts, and exportable as a prompt pack (a small JSON file) that the Python edition reads too

## Persona

Settings -> Persona lets the assistant "learn" who it's talking to - a standing sense of who you are, not just isolated facts. Everything here is optional and costs nothing in prompt size when left blank:

- Identity - a name and personality for the assistant
- About you - a short standing bio, included on every turn unconditionally
- Writing style - tone, length, emoji use and vocabulary, formatting to avoid (Markdown, headers, tables, lists), habits to avoid (flattery, em dashes, the "not just X, it's Y" phrasing), plus free text for anything else

## Modules

Every capability beyond the core chat is a self-contained module, independently enabled/disabled in Settings -> Modules. A disabled module's tools are never offered to the model at all. Currently:

- Web search - searches the web via a swappable engine (SearXNG, Exa, Context.dev, Tavily, or Firecrawl; the archived WPF edition has Jina and neither Exa nor Context.dev); the API key boxes (here and under Lemonade) show dots, with an eye button to see what you typed
- Web reader - fetches and reads a specific web page's text via the same swappable engine, with real SSRF protection when using direct fetch; also exposes a multi-page site crawl (up to 30 pages, following internal links) when a Firecrawl API key is configured
- File system access - reads and writes files in specific sandboxed folders only, with an approval dialog before any write
- Coder - code-aware search/read/edit tools over the same sandboxed folders, with syntax-checked edits
- MCP servers - connects to external MCP servers (started as a program, or reached at a web address) and exposes their tools; one button adds Lemonade's own tools (speech to text, picture drawing, model management, web search). Blazor and Avalonia link to sites that list servers (github.com/mcp, mcpservers.org, mcpmarket.com). Each server asks permission before a tool runs (Blazor and Avalonia; a switch per server skips the question for tools the server marks read-only, which is on for Lemonade's own tools), and single tools can be switched off under each server. Lemonade's own web search is left out (shown greyed out) while the app's own web search is on. Scheduled jobs cannot ask, so they refuse tools that need permission unless the job's own switch allows it
- Image generation - generates images from a text prompt via Lemonade's configured image model
- Scheduler - runs a saved prompt through the full tool-enabled assistant on a cron schedule. Each job can do without any of the switched-on modules and MCP servers, can use its own search and page-reading service, and can draw on a knowledge base of reference documents (the passages that match its prompt are added, and it gets a search tool for more; Blazor and Avalonia). Run now tries a job straight away; each run's chat ends with when it finished and how long it took; limits for one run (time, tool rounds, longest reply) are set in Settings; a reply cut off at the limit is continued automatically, and a run that is still cut off is marked "cut short". A long run that outgrows the model's context window carries on: the results of older tool calls are shortened in what the model is sent, while the saved chat keeps them whole. For a server that is slow to read a very long conversation again, a size limit in Settings -> Scheduler does this earlier (off by default, because each cut makes the server read the conversation again and the model may fetch the same pages twice). A job that keeps making the same tool call is stopped: a call with the same arguments runs at most twice, whether it worked or failed, unless its result has since been shortened, and a model that carries on has just that tool switched off, so it can still save or send its report. If there is nothing else to work with, or it keeps asking anyway, all its tools are switched off and it is told to write its answer from what it has found. On the last tool round every chat is told why its tools are gone and to write its answer. The job list says when each running job started, the header says when a job is running, and switching to a different model meanwhile asks first
- Knowledge Bases - lets a chat attach ingested files/folders/websites/pasted text/pictures (pictures are read by the vision model that is loaded) so relevant content is folded into replies. Each knowledge base records its embedding model, and one button re-embeds it if that model changes. In Blazor and Avalonia a folder can be brought up to date (Avalonia: Check for changes; Blazor: Update from folder, picking the folder again): only new and changed files are read again and deleted ones dropped. A chat model that is already loaded also writes a short summary of each document in the background (never loading one for it); summaries are searched with the documents, which helps broad questions, and can be read in Settings
- Auto-backup - periodically zips the data folder (including all settings) to a separate folder as a safety net; off by default
- Memory (Blazor and Avalonia) - the remember and recall tools: ask the assistant to "remember that..." and it saves the fact at once and says so, and it can look up what it remembers. Facts you simply mention are still picked up automatically after each reply. On by default

## Keeping prompts small

A deliberate design priority throughout:

- A stable, cacheable system prompt - only genuinely stable content lives here, so Lemonade's prefix-based KV-cache can actually reuse work between turns
- Volatile per-turn content (memories, knowledge-base results) is folded into the outgoing message only, never into the stored conversation
- Short-term compaction - once context usage (against the size the model was loaded with) crosses a threshold, older messages get summarized into a running paragraph; nothing is lost from the actual saved transcript. If Lemonade still refuses a request as too long, older messages are summarized and it is sent once more
- A long tool result (a big web page, say) is handed over in pieces, and the model reads on with a built-in `read_more` tool, so nothing is lost and no single result fills the context
- A saved file can be handed to a tool by name (Blazor and Avalonia): the model gives `{{file:report.html}}` as the argument, so a long report is emailed exactly as saved without being written out a second time
- Long-term memory is capped and similarity-filtered, so old conversations don't bloat every future prompt just by existing - reviewable, editable, and deletable at any time in Settings -> Memories, where Blazor and Avalonia can also export everything remembered as a **memory pack** (a small JSON file) and import one, from this or another copy of Citraia, Python edition included
- Images are stripped from history except the newest occurrence
- A disabled module's tools are never included in the request at all

## Organization

- Folders and tags for the sidebar
- Full-text search across all chats (titles, message text, folder names and tags - Avalonia and Blazor), with the matching words highlighted; in Blazor and Avalonia, opening a result scrolls to the message that matched and marks the words in it
- Built-in https (Blazor): `--https` serves the page over `https://` with a certificate the app makes for itself, so the browser allows the microphone from another computer
- Find in this chat (Blazor and Avalonia): Ctrl+F or the magnifier in the header marks every match in the open chat, says how many there are and steps through them with Enter and Shift+Enter
- Auto-tagging (e.g. `image`, `scheduled`) so a session's origin is visible at a glance
- Export any chat to Markdown, with thinking/tool use/images all preserved

## Data & security

- Everything lives under one portable data folder (database, generated/attached images, workspace files, settings) - copy it anywhere and it travels with you
- File system and Coder access is sandboxed to explicitly configured root folders, with an approval dialog before any write
- Web reader's direct-fetch path (the default, when no external search engine is configured) has real SSRF protection, tested against a genuine local-network bypass attempt during development
- Content fetched from the web is sanitized before it reaches the model - invisible/lookalike characters are stripped so a malicious page can't hide instructions in plain sight

## Where things live

- `Citraia_WPF\`, `Citraia_Avalonia\`, `Citraia_Blazor\` - the application source, one folder per edition
- `data\appsettings.json` (inside each app's portable data folder, next to the built binaries) - Lemonade URL, SearXNG URL, API keys for search providers, module toggles, and every other runtime setting; almost all of it is also editable live from the Settings screen without a restart. The three editions share the same database schema and settings layout; each keeps its own data folder
- `screenshots\` - screenshots of each edition (see below)

## AI-assisted development

Not vibe coded, but vibe assisted. AI helped with ideas, inspiration, and pointers, but code was reviewed, understood, tested, and validated by a human.

## Screenshots

Each edition has its own page of screenshots:

- **[WPF screenshots](screenshots/WPF.md)** - the original Windows desktop app
- **[Avalonia screenshots](screenshots/Avalonia.md)** - the cross-platform desktop app (light, plus a dark-mode view)
- **[Blazor screenshots](screenshots/Blazor.md)** - the browser edition (light, plus a dark-mode view)

**Avalonia, dark mode**

![Avalonia in dark mode](<screenshots/Avalonia/Overview (dark).png>)

**Blazor, light**

![Blazor in the browser](<screenshots/Blazor/Overview.png>)
