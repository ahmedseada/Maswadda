# Maswadda's AI features: what it has, and what it could have

**Keep this list true.** Whoever adds, finishes, changes or removes an AI feature updates its box, its row and the totals here, in the same commit.

**Only Idrak.** This list holds only features that Idrak does. A feature that Idrak cannot do is not listed and not built. Taken off on 24 December 2026, because Idrak does not do them: N3, W14, V16, I12 and M7.

Name a feature by its ID, for example "build S2". An ID is never used again for something else. Checked against the code on 24 December 2026; R9 on 25 December 2026, R5, C19, C20, C21, W17, W18 and M11 on 27 December 2026.

## Totals

Maswadda has **78 AI features**: 76 done and 2 partly done. **32 more** are worth building, and 14 were tried or removed.

| Group | Done | Partly | Possible | Checked with a real model |
|---|---|---|---|---|
| Writing | 12 | 0 | 3 | 6 |
| Search | 4 | 0 | 3 | 3 |
| Voice and audio | 9 | 1 | 5 | 3 |
| Images and documents | 4 | 0 | 4 | 0 |
| Code | 16 | 0 | 0 | 13 |
| Organizing | 10 | 0 | 3 | 8 |
| Learning | 5 | 0 | 5 | 2 |
| Chat and research | 6 | 0 | 3 | 4 |
| Models and settings | 7 | 0 | 3 | 2 |
| Connections | 3 | 1 | 3 | 1 |
| **All** | 76 | 2 | 32 | 42 |

Of the 78 features, 42 have a recorded run with a real model. For the other 36 the project records automatic tests only. Some of them also have a test for a real model, but no result is written down. The 14 left out are counted apart, in their own list.

## Marks

| Mark | Meaning |
|---|---|
| `[x]` | Done: you can reach it in the app |
| `[ ]` | Not built, or only partly (then it says what is missing) |
| ✅ | A run with a real model is recorded in the project. It does not mean the answers are always good |
| ☑ | Built, checked only by tests |
| ⏸ | On hold since 24 December 2026: do not start it without the owner's consent |
| **Must have**, Useful, Good to have | How much it would help |
| S, M, L | Work: small, medium, large |

**Model size, and your 8 GB GPU**

| Size | Meaning | Possible features | Fits your GPU? |
|---|---|---|---|
| No model | No model at all | 1 | Yes |
| Tiny | Under 100 million parameters. Runs anywhere | 6 | Yes |
| Small | 0.1 to 1 billion | 3 | Yes |
| Medium | 1 to about 8 billion | 18 | Mostly. Qwen2.5-Coder-7B was measured and fits whole; the others should fit when compressed to 4 bits. One big model at a time |
| Huge | Over 8 billion | 4 | No. It would run partly in main memory, slowly |

The app has no size setting: the user chooses any installed model, and Idrak decides how it runs.

## Best next

| # | Feature | Model | Work | Why |
|---|---|---|---|---|
| 1 | **I7** Ask about a picture | Medium | M | Opens I8, S5 and I9. Needs your yes for picture-reading models |
| 2 | **O12** Plan my day | Medium | M | O11, W9 and V9 now make tasks with dates; this puts them in order |
| 3 | **W11** Write a message from my notes | Medium | S | Small work, used often |
| 4 | **O15** Title and tag a whole pad at once | Medium | M | O1 already does it for one card |
| 5 | **L6** Lecture to flashcards | Medium | S | Joins the transcript and the questions that exist already |

**On hold, for later:** reading text from pictures (OCR) and watching folders: I8, I9, I10 and N4. The owner must agree before any of them starts. The owner agreed to S4 and I11 on 24 December 2026. What already works stays in the app.

C19, C20, C21 and W17: the owner agreed on 27 December 2026 that they are built. They are done since that day. W18: the owner agreed on 27 December 2026 that it is built, and it is done since that day. M11: the owner agreed on 27 December 2026 that it is built, for the Chat card and for the chat with the pad, and it is done since that day.

## Feature tree

Each line shows its box, then in brackets the model size and:

- for features Maswadda has: done or partly, and ✅ (run with a real model) or ☑ (tests only);
- for possible features: the work (S small, M medium, L large) and how much it would help.

Boxes: `[x]` done, `[~]` partly done, `[ ]` not built. Change a box here together with the checklist below.

```text
Maswadda AI
├── Writing
│   ├── [x] W1 Summarize a card  [Small | done | ☑]
│   ├── [x] W2 Rewrite a card  [Small | done | ☑]
│   ├── [x] W3 Translate Arabic and English  [Small | done | ☑]
│   ├── [x] W4 Give a card a title  [Small | done | ☑]
│   ├── [x] W5 Suggest bullets for a topic  [Small | done | ☑]
│   ├── [x] W6 Watch the answer being written  [Same as the action | done | ☑]
│   ├── [x] W7 An AI persona for each pad  [Small | done | ✅]
│   ├── [x] W10 Correct my writing  [Medium | done | ✅]
│   ├── [x] W8 Turn a note into the right card  [Medium | done | ✅]
│   ├── [x] W9 Action items with person and date  [Medium | done | ✅]
│   ├── [x] W17 Pad to slides  [Medium | done | ✅]
│   ├── [x] W18 Fill any card  [Medium | done | ✅]
│   ├── [ ] W11 Write a message from my notes  [Medium | work S | Useful]
│   ├── [ ] W12 Translate a whole pad  [Medium | work M | Useful]
│   └── [ ] W13 Write a report from a pad  [Huge | work L | Useful]
├── Search
│   ├── [x] S1 Search by meaning  [Small | done | ☑]
│   ├── [x] S2 Ask my pads  [Small | done | ✅]
│   ├── [x] S3 Related cards  [Small | done | ✅]
│   ├── [x] S4 Ask a PDF card  [Small | done | ✅]
│   ├── [ ] S5 Find a picture by what it shows  [Medium | work M | Useful]
│   ├── [ ] S6 Find a spoken sentence  [Tiny | work M | Useful]
│   └── [ ] S7 Notes that disagree  [Medium | work M | Good to have]
├── Voice and audio
│   ├── [x] V1 Turn a voice note into text  [Tiny | done | ✅]
│   ├── [x] V2 Subtitles and a clickable transcript  [Tiny | done | ☑]
│   ├── [x] V3 Dictate into any field  [Tiny | done | ☑]
│   ├── [x] V4 Voice commands  [Tiny | done | ☑]
│   ├── [x] V5 Dictate straight into cards  [Tiny | done | ☑]
│   ├── [x] V6 Speak a card  [Tiny | done | ☑]
│   ├── [x] V7 Narrated tour of a pad  [Tiny | done | ☑]
│   ├── [~] V8 Follow the words of a script  [Tiny | partly | ☑]
│   ├── [x] V10 Read the selection aloud now  [Tiny | done | ✅]
│   ├── [x] V9 Meeting page from a recording  [Medium | done | ✅]
│   ├── [ ] V11 Chapters for long recordings  [Medium | work M | Useful]
│   ├── [ ] V12 Mark doubtful sentences  [Tiny | work S | Useful]
│   ├── [ ] V13 Skip the silences  [No model | work S | Good to have]
│   ├── [ ] V14 Talk with Maswadda  [Medium | work M | Good to have]
│   └── [ ] V15 My own voice for tours  [Tiny | work L | Good to have]
├── Images and documents
│   ├── [x] I1 Read the text in a picture  [Tiny | done | ☑]
│   ├── [x] I2 Click the text lines in a picture  [Tiny | done | ☑]
│   ├── [x] I6 Suggest a GIF for a card  [Small | done | ☑]
│   ├── [ ] I7 Ask about a picture  [Medium | work M | Must have]
│   ├── [ ] I8 Photo of a table to a Table card  [Medium | work M | Must have | ⏸ on hold]
│   ├── [ ] I9 Whiteboard photo to cards  [Medium | work L | Useful | ⏸ on hold]
│   ├── [ ] I10 Error screenshot to an answer  [Small | work S | Useful | ⏸ on hold]
│   └── [x] I11 Text from PDF cards, scans too  [Tiny | done | ☑]
├── Code
│   ├── [x] C1 Complete code at the cursor  [Small | done | ☑]
│   ├── [x] C2 Checker: explain, diagnose, validate  [Small | done | ✅]
│   ├── [x] C3 Checker: draft a goal, write a snippet  [Small | done | ✅]
│   ├── [x] C4 Write code for a task  [Medium | done | ☑]
│   ├── [x] C5 Write and run tests for a task  [Medium | done | ✅]
│   ├── [x] C6 Turn mixed cards into code or a prompt  [Small | done | ☑]
│   ├── [x] C7 A better prompt for Claude Code or another agent  [Small | done | ✅]
│   ├── [x] C8 Ask the project folder  [Medium | done | ✅]
│   ├── [x] C9 What did Claude Code change?  [Medium | done | ✅]
│   ├── [x] C10 Translate code to another language  [Medium | done | ✅]
│   ├── [x] C11 Diagram from code  [Medium | done | ✅]
│   ├── [x] C12 Local coding helper  [Medium | done | ✅]
│   ├── [x] C14 Improve this code  [Medium | done | ✅]
│   ├── [x] C19 Explain Error card  [Medium | done | ✅]
│   ├── [x] C20 Ask the database  [Medium | done | ✅]
│   └── [x] C21 Code to docs  [Medium | done | ✅]
├── Organizing
│   ├── [x] O1 Sort and tag cards  [Small | done | ✅]
│   ├── [x] O4 Find near-duplicate cards  [Small | done | ✅]
│   ├── [x] O5 Suggest the right pad for a card  [Small | done | ✅]
│   ├── [x] O6 Mind map from a prompt  [Small | done | ☑]
│   ├── [x] O7 Read many files in the background  [Tiny | done | ☑]
│   ├── [x] O8 Ask Maswadda to change the pad  [Medium | done | ✅]
│   ├── [x] O9 Suggest links between cards  [Small | done | ✅]
│   ├── [x] O10 My week in one card  [Medium | done | ✅]
│   ├── [x] O11 Break a task into steps  [Medium | done | ✅]
│   ├── [ ] O12 Plan my day  [Medium | work M | Useful]
│   ├── [x] O13 Empty the Inbox in one go  [Small | done | ✅]
│   ├── [ ] O14 My own labels  [Small | work M | Useful]
│   └── [ ] O15 Title and tag a whole pad at once  [Medium | work M | Useful]
├── Learning
│   ├── [x] L1 Flashcards with spaced repetition  [Small | done | ✅]
│   ├── [x] L2 Questions written by AI  [Small | done | ☑]
│   ├── [x] L3 Spoken quiz  [Tiny | done | ☑]
│   ├── [x] L4 AI judge for answers  [Medium | done | ☑]
│   ├── [x] L5 Explain it more simply  [Medium | done | ✅]
│   ├── [ ] L6 Lecture to flashcards  [Medium | work S | Useful]
│   ├── [ ] L7 Practice exam  [Medium | work M | Useful]
│   ├── [ ] L8 Word list with sound  [Medium | work M | Useful]
│   ├── [ ] L9 Pronunciation practice  [Tiny | work M | Good to have]
│   └── [ ] L10 A tutor that asks back  [Huge | work M | Good to have]
├── Chat and research
│   ├── [x] R1 Continue a thread from a card  [Small | done | ☑]
│   ├── [x] R2 Web research with sources  [Small | done | ☑]
│   ├── [x] R3 Chat beside the pad  [Small | done | ✅]
│   ├── [x] R4 Ask a web page  [Small | done | ✅]
│   ├── [x] R5 Pad agent  [Medium | done | ✅]
│   ├── [ ] R6 Research into a comparison  [Medium | work M | Useful]
│   ├── [ ] R7 Deep research  [Huge | work L | Good to have]
│   ├── [ ] R8 Challenge my decision  [Medium | work S | Good to have]
│   └── [x] R9 Chat card  [Small | done | ✅]
├── Models and settings
│   ├── [x] M1 Get and manage models  [No model | done | ☑]
│   ├── [x] M2 Choose the device for each model  [No model | done | ✅]
│   ├── [x] M3 AI Doctor and "can it run here"  [No model | done | ☑]
│   ├── [x] M4 Model Arena  [Any two models | done | ☑]
│   ├── [x] M5 Keep AI light  [No model | done | ☑]
│   ├── [x] M6 See if the selection fits the model  [No model | done | ☑]
│   ├── [x] M11 Model settings in the chat  [Any chat model | done | ✅]
│   ├── [ ] M8 Faster answers from big models  [Medium | work S | Useful]
│   ├── [ ] M9 Run a model bigger than the GPU  [Huge | work M | Good to have]
│   └── [ ] M10 Learn my writing style  [Small | work L | Good to have]
└── Connections
    ├── [x] N1 Maswadda as tools for Claude Code  [No model | done | ☑]
    ├── [x] N2 Use other MCP servers  [No model | done | ☑]
    ├── [ ] N4 Watch a folder  [Tiny | work M | Useful | ⏸ on hold]
    ├── [ ] N5 Share the model with other apps  [Medium | work M | Good to have | needs Idrak.AspNetCore]
    ├── [ ] N6 Phone companion  [Tiny | work L | Good to have | needs Idrak.Maui]
    ├── [~] N7 Idrak's events on the pad  [No model | partly done | ☑]
    └── [x] N8 An event starts AI work  [Medium | done | ✅]
```

## Checklist

### Writing

- [x] **W1 Summarize a card** ☑ A long note becomes a short summary in a new card linked to it.
- [x] **W2 Rewrite a card** ☑ Turns a note into formal Arabic, short bullets, a table or a checklist.
- [x] **W3 Translate Arabic and English** ☑ Translates a note and turns its reading direction around.
- [x] **W4 Give a card a title** ☑ Writes a title of 4 to 6 words.
- [x] **W5 Suggest bullets for a topic** ☑ Type a topic, get a bullet list, drop it on the pad.
- [x] **W6 Watch the answer being written** ☑ Every answer you read appears word by word, and before it what the model thinks, if it can think. Nothing is saved before you accept it.
- [x] **W7 An AI persona for each pad** ✅ One pad answers as a teacher, another in formal Arabic. Five ready personas, or write your own.
- [x] **W10 Correct my writing** ✅ Fixes spelling and grammar in Arabic or English and shows every change, so you accept it knowingly.
- [x] **W8 Turn a note into the right card** ✅ "Call Sara Sunday at 5, 0100…" becomes a Reminder and a Contact; "A is cheaper but slower than B" becomes a table to compare them in. You approve first.
- [x] **W9 Action items with person and date** ✅ From messy meeting notes: "Omar sends the invoice by Thursday" becomes a task with a name, a date and a reminder.
- [x] **W17 Pad to slides** ✅ A pad or the selected cards become a short slide show: a title and three or four points for each part, with the pictures and code of its cards. You change the slides, then show them full screen.
- [x] **W18 Fill any card** ✅ A ✦ button on every card that holds text or fields: type or say what should be in it, press Send, and your model writes it in the form of that card. You see it first and accept it. It fills a card and never runs it.
- [ ] **W11 Write a message from my notes** (Useful · Medium model · work S) Select five cards and get a client email, a status update or a formal Arabic letter.
- [ ] **W12 Translate a whole pad** (Useful · Medium model · work M) Makes a second pad in the other language with the same layout, and keeps names and terms the same on every card.
- [ ] **W13 Write a report from a pad** (Useful · Huge model · work L) 40 research cards become a structured report, section by section, with a link back to the card behind each part.

### Search

- [x] **S1 Search by meaning** ☑ Finds a card on any pad even when you use other words, in Arabic or English.
- [x] **S2 Ask my pads** ✅ "What did we decide about hosting?" gives a short answer in Arabic or English, with the cards it came from; click one to go to it, also on another pad.
- [x] **S3 Related cards** ✅ Open a card and see the five closest cards from all pads, in Arabic or English; click one to go to it.
- [x] **S4 Ask a PDF card** ✅ "What is the notice period in this contract?" gets an answer with its page numbers; click one to open that page.
- [ ] **S5 Find a picture by what it shows** (Useful · Medium model · work M) Search "whiteboard with a blue diagram" and find the photo, because each picture got a one-line description.
- [ ] **S6 Find a spoken sentence** (Useful · Tiny model · work M) Search a word and jump to the second in the recording where it was said.
- [ ] **S7 Notes that disagree** (Good to have · Medium model · work M) "Budget is 40k" on one pad and "50k" on another are shown side by side.

### Voice and audio

- [x] **V1 Turn a voice note into text** ✅ Transcribes a recording in Arabic or English.
- [x] **V2 Subtitles and a clickable transcript** ☑ Shows each sentence with its time; click to jump, search inside it, save .SRT or .VTT.
- [x] **V3 Dictate into any field** ☑ Speak and the words land at the cursor.
- [x] **V4 Voice commands** ☑ Say "new note" or "ملاحظة جديدة"; answer "Run this?" with yes or نعم.
- [x] **V5 Dictate straight into cards** ☑ Talk freely; each pause starts a new card.
- [x] **V6 Speak a card** ☑ Makes an audio card that reads the note aloud.
- [x] **V7 Narrated tour of a pad** ☑ Reads the pad card by card while the view moves; can shorten long cards and export one MP3 or WAV with chapters.
- [ ] **V8 Follow the words of a script** ☑ Partly. Lights up each word of a pasted script while the recording plays. Missing: no such model is in the download list, so you must link one yourself. Without it the app says so; the guessed word times were removed on 24 December 2026.
- [x] **V10 Read the selection aloud now** ✅ Select a paragraph and hear it at once, without making an audio card.
- [x] **V9 Meeting page from a recording** ✅ A one-hour recording becomes a pad: summary, decisions, tasks, and each item plays its moment.
- [ ] **V11 Chapters for long recordings** (Useful · Medium model · work M) A lecture gets named chapters: "Introduction", "Second law", "Exercises".
- [ ] **V12 Mark doubtful sentences** (Useful · Tiny model · work S) Sentences that the transcriber was unsure about are underlined; click to hear and fix them.
- [ ] **V13 Skip the silences** (Good to have · No model · work S) Plays a slow lecture without its long pauses.
- [ ] **V14 Talk with Maswadda** (Good to have · Medium model · work M) Ask aloud, hear the answer, hands free while you cook or drive.
- [ ] **V15 My own voice for tours** (Good to have · Tiny model · work L) Record a few clips and tours speak in your voice. Only with the speaker's recorded consent.

### Images and documents

- [x] **I1 Read the text in a picture** ☑ Puts the printed Arabic or Latin text of a photo or screenshot on the card.
- [x] **I2 Click the text lines in a picture** ☑ Draws a box on each line of text, so you can copy just that line.
- [x] **I6 Suggest a GIF for a card** ☑ Reads the card and proposes search words for GIPHY.
- [ ] **I7 Ask about a picture** (**Must have** · Medium model · work M) "What is the total on this receipt?" or "Explain this chart".
- [ ] **I8 Photo of a table to a Table card** ⏸ **On hold.** (**Must have** · Medium model · work M) Photograph a printed or handwritten table and get rows and columns you can edit.
- [ ] **I9 Whiteboard photo to cards** ⏸ **On hold.** (Useful · Medium model · work L) Sticky notes and boxes on a photo become cards in the same places, joined by the same arrows.
- [ ] **I10 Error screenshot to an answer** ⏸ **On hold.** (Useful · Small model · work S) Paste a screenshot of an error; Maswadda reads it and opens the Checker with it.
- [x] **I11 Text from PDF cards, scans too** ☑ Read every page of a PDF card and keep the text with it: search finds it and names the page. Pages without text are read like photos.

### Code

- [x] **C1 Complete code at the cursor** ☑ Fills the gap between the code before and after the cursor; also works in text cards.
- [x] **C2 Checker: explain, diagnose, validate** ✅ Explains code, finds the cause of a stack trace, or checks a task against its criteria. Never changes code.
- [x] **C3 Checker: draft a goal, write a snippet** ✅ Drafts the goal and acceptance criteria, then writes one small fix as a new Code card.
- [x] **C4 Write code for a task** ☑ Plans a change, writes it in a safe copy, shows each difference, then you apply or discard.
- [x] **C5 Write and run tests for a task** ✅ Plans tests per criterion, writes them, runs them in a sandbox and gives a verdict. Works without a repository, in a draft folder.
- [x] **C6 Turn mixed cards into code or a prompt** ☑ Reads your notes, pictures and recordings together and writes code or a prompt for a coding agent.
- [x] **C7 A better prompt for Claude Code or another agent** ✅ Before sending, offers the related cards and the files that matter to tick, shows how long the prompt is, and says what did not fit.
- [x] **C8 Ask the project folder** ✅ "Where do we check the licence?" answers with file names and line numbers; click one to open the file there. With small models it is often wrong: use it to find the place.
- [x] **C9 What did Claude Code change?** ✅ After a session, the folder's changes become a plain summary card, and a commit message you can copy. The Git window writes a commit message for the staged files.
- [x] **C10 Translate code to another language** ✅ A C# helper becomes TypeScript in a linked card. The original stays, and the result is not run or tested.
- [x] **C11 Diagram from code** ✅ A class or a flow becomes a Mermaid card. You see the drawing and can edit its text first.
- [x] **C12 Local coding helper** ✅ In an Agentic Code card, a model on your PC does a coding job in a safe copy of a folder: it reads, searches and edits, and you see each step. It runs no commands; Maswadda runs the tests itself. You apply or discard the changes. Beside each model stands what it did in our small test. With real models the card itself works, but models of 7 to 8 billion parameters hardly ever solve a job: 2 of 10 tries with Qwen3-8B, none with Qwen2.5-Coder-7B.
- [x] **C14 Improve this code** ✅ A code card gets a cleaner version, with doc comments if you want them; you see every change before you take it, and one undo brings the old code back.
- [x] **C19 Explain Error card** ✅ Paste an error or a stack trace into a small card: the likely cause and what to try are written below it, in English or Arabic.
- [x] **C20 Ask the database** ✅ On a Database card, ask in Arabic or English, "which customers never ordered anything?": the query is written into the card and not run. You read it, press Run, and get the rows.
- [x] **C21 Code to docs** ✅ A code card or a linked folder gets a README or a page about its classes and methods, as a Markdown card. The names come from the code, not from the model. No file is changed.

### Organizing

- [x] **O1 Sort and tag cards** ✅ Marks each card as task, decision, risk or idea and colours it.
- [x] **O4 Find near-duplicate cards** ✅ Lists cards that say the same thing and merges them if you agree.
- [x] **O5 Suggest the right pad for a card** ✅ Ranks your pads for a card and moves it in one click; can start by itself in a pad named "Inbox".
- [x] **O6 Mind map from a prompt** ☑ Describe a topic and get linked cards.
- [x] **O7 Read many files in the background** ☑ Takes the text out of many pictures and recordings in a queue you can pause.
- [x] **O8 Ask Maswadda to change the pad** ✅ Type "arrange the tasks in a grid", check the preview, run it, undo it. Needs a model, and works best with one of about 8 billion parameters. "Think first" (on at the start) is slower and right more often. On 78 requests it had not seen, half English and half Arabic, Qwen3-8B got 71 right and Qwen3-1.7B 40.
- [x] **O9 Suggest links between cards** ✅ Dotted lines show cards of the pad that belong together; click one to keep it as a normal connection.
- [x] **O10 My week in one card** ✅ On one click: what changed, what you decided, which tasks are still open, with links. No automatic run on Sundays yet.
- [x] **O11 Break a task into steps** ✅ "Move the office" becomes eight smaller tasks under it.
- [ ] **O12 Plan my day** (Useful · Medium model · work M) Puts the open tasks of all pads in an order for today and says why.
- [x] **O13 Empty the Inbox in one go** ✅ One list for every loose card: card, suggested pad, tick, move all.
- [ ] **O14 My own labels** (Useful · Small model · work M) Put "Client", "Home" or "Idea" on a few cards and new cards get the same labels.
- [ ] **O15 Title and tag a whole pad at once** (Useful · Medium model · work M) All untitled cards get a title and a tag in one pass, shown as one list to approve.

### Learning

- [x] **L1 Flashcards with spaced repetition** ✅ Makes cards from questions, terms, tables and outlines, marks your answer by meaning and brings back what you forgot.
- [x] **L2 Questions written by AI** ☑ Writes questions for notes that have none.
- [x] **L3 Spoken quiz** ☑ Reads the question aloud and listens to your answer.
- [x] **L4 AI judge for answers** ☑ A second opinion on an answer that is worded differently.
- [x] **L5 Explain it more simply** ✅ "Explain this for a 12-year-old, with an example", in Arabic or English.
- [ ] **L6 Lecture to flashcards** (Useful · Medium model · work S) A recording or a photo of a page becomes notes and then flashcards.
- [ ] **L7 Practice exam** (Useful · Medium model · work M) Ten multiple-choice questions from a pad, with a score and the card behind each answer.
- [ ] **L8 Word list with sound** (Useful · Medium model · work M) A text becomes Arabic–English word cards with an example and a spoken voice.
- [ ] **L9 Pronunciation practice** (Good to have · Tiny model · work M) Read a sentence aloud and see which words were not understood.
- [ ] **L10 A tutor that asks back** (Good to have · Huge model · work M) Talks through a topic with questions instead of answers and remembers what you missed.

### Chat and research

- [x] **R1 Continue a thread from a card** ☑ Ask a follow-up in a linked card; the reasoning goes in its own folded card.
- [x] **R2 Web research with sources** ☑ Finds pages, reads them, writes a summary with [1] marks and drops link cards.
- [x] **R3 Chat beside the pad** ✅ Select cards or choose them with @, choose the model, ask, keep talking, and put an answer on the pad by a button or by dragging it there.
- [x] **R4 Ask a web page** ✅ A Link card gets "Summarize Page" and "Ask This Page…"; the answer comes from the text of the page and can become a linked card.
- [x] **R5 Pad agent** ✅ Switch on "Agent" in a Chat card and ask for a change: "move the meeting to 11 and colour the card red". The model finds the cards, shows every change before and after, and changes the pad only when you accept. It also hands a text to the chat's model ("write a mail to Sara"), translates, summarizes or explains a card, searches all pads, makes, opens and names pads, sets a timer, a reminder or an event, folds cards, changes the look of the app and saves the pad as a picture. The agent can have its own model, beside the one of the chat.
- [ ] **R6 Research into a comparison** (Useful · Medium model · work M) "Compare three NAS boxes" fills a comparison table, with the source of each cell.
- [ ] **R7 Deep research** (Good to have · Huge model · work L) Works for an hour, reads many pages, follows new questions, writes a sourced report.
- [ ] **R8 Challenge my decision** (Good to have · Medium model · work S) Reads a table of options and lists what you forgot and what would change the result.
- [x] **R9 Chat card** ✅ A conversation that lives on the pad and is still there after a restart. Type @ or draw a line to talk about a card; without one it finds the right cards of this pad and names them.

### Models and settings

- [x] **M1 Get and manage models** ☑ Recommended models by size, download, link a folder, remove. Every choice of a chat model can also get more models: 37 from tiny to very large, or any other by its name.
- [x] **M2 Choose the device for each model** ✅ Runs a model on the CPU, the GPU or both. If the chosen device fails, the feature stops and gives Idrak's reason.
- [x] **M3 AI Doctor and "can it run here"** ☑ Says why a feature cannot run and how to fix it.
- [x] **M4 Model Arena** ☑ Compares models on your own cards: side by side, blind vote, scores.
- [x] **M5 Keep AI light** ☑ Unloads every idle model after the minutes you set; Eco mode limits threads and memory and waits on battery.
- [x] **M6 See if the selection fits the model** ☑ Counts the selected cards with the chat model's own tokenizer. Without one it says that the count is not available.
- [x] **M11 Model settings in the chat** ✅ The gear beside the model in the Chat card and in the chat with the pad: choose a smaller format of the model's weights, see before loading whether it fits, save a smaller copy of a GGUF model, and set the context length and how it answers.
- [ ] **M8 Faster answers from big models** (Useful · Medium model · work S) The small Qwen drafts and the 8B checks: the same answer, sooner.
- [ ] **M9 Run a model bigger than the GPU** (Good to have · Huge model · work M) Loads a 30B model partly in main memory for a task you leave running.
- [ ] **M10 Learn my writing style** (Good to have · Small model · work L) Trains a small add-on from notes you choose, so rewrites sound like you. All on your PC.

### Connections

- [x] **N1 Maswadda as tools for Claude Code** ☑ Claude Code or an editor can read pads, search, add and link cards, read pictures and transcribe audio: 12 tools.
- [x] **N2 Use other MCP servers** ☑ Connect an MCP server and run its tools yourself, then drop the result as a card. An **MCP Tool** card keeps one tool on the pad with its fields and its last answer; it runs only on your click.
- [ ] **N4 Watch a folder** ⏸ **On hold.** (Useful · Tiny model · work M) New photos, recordings and screenshots become cards with their text already read.
- [ ] **N5 Share the model with other apps** (Good to have · Medium model · work M · needs Idrak.AspNetCore) Editors and scripts on this PC use the model that Maswadda already loaded.
- [ ] **N6 Phone companion** (Good to have · Tiny model · work L · needs Idrak.Maui) Record a thought on an Android phone; it arrives as a card with its text.
- [ ] **N7 Idrak's events on the pad** ☑ **Partly.** An Event card lights up when Idrak reports it: a training starts or ends, memory ran short and was recovered, work moved to the processor, a device failed, an MCP client connected. Missing: "a model finished answering", because Idrak does not report it.
- [x] **N8 An event starts AI work** ✅ A Hook card lets the chosen model summarize, translate or tag the text of an event into a linked card, or answer a yes/no question before the hook works. "When…" on any card or task offers the same four.

## Tried and left out, or removed

| ID | Feature |  | Why | What would change the answer |
|---|---|---|---|---|
| X1 | Continue writing | Left out | Qwen3-0.6B gave a usable sentence for 4 of 5 English notes and 1 of 5 Arabic notes | Try again with Qwen3-8B |
| X2 | Arabic speech straight to English text | Left out | whisper-tiny and whisper-base wrote unrelated English | Try whisper-small, or transcribe first and then use W3 |
| X3 | Teach the transcriber names from the pad | Left out | Names got much better with whisper-base (72 wrong words of 90 fell to 26), but whisper-tiny wrote the hint into noise, and it sometimes looped | Use it only with whisper-small or larger, after a test |
| X4 | Clean the sound before transcribing a file | Left out | More wrong words: 167 to 177 of 420 (tiny), 124 to 142 (base) | A better cleaner. A bigger Whisper will likely help more |
| X5 | Try again when a recording is hard | Left out | The retry made noisy Arabic worse | A larger Whisper |
| X6 | Tag cards by scoring a fixed list | Left out | 8 of 20 right against 12 with O1 (0.6B); 15 against 18 (1.7B) | A larger or trained model |
| X7 | Real tool calls for board commands | Left out | 9 of 68 right against 16 for the present way | Done with Qwen3-8B as R5; the board commands stay as they are |
| X8 | Reuse the start of a prompt between actions | Left out | Our prompts are too short: nothing was reused | Long shared instructions |
| X9 | Text from PDF cards | Removed | Maswadda had its own PDF reader, which repeated what Idrak does | Newer Idrak packages; see I11 and S4 |
| I3 | Read tick boxes and symbols in a photo | Removed | No model: shape rules of Maswadda's own named the symbols, with made-up scores. Idrak has the classifier but no ready model for it. Cards made with it stay | A model for tick boxes that Idrak can download and load (`RegionClassifier`) |
| I4 | Cut out the subject of a photo, and "Make a Sticker from This Image" | Removed | No model: a contrast rule of Maswadda's own chose the subject. Idrak has no ready cut-out model. Cards made with it stay | A segmentation model that Idrak can download and load (`ModelSegmenter`) |
| I5 | Split a screenshot into parts | Removed | No model: rules of Maswadda's own merged and named the panels, with made-up scores. Idrak has no ready detection model. Cards made with it stay | A detection model that Idrak can download and load (`ModelDetector`) |
| O2 | Organize a pad by topic | Removed | Maswadda's own code sorted the cards into groups. Idrak has none for that. Pads arranged with it stay as they are | Grouping (clustering) in Idrak |
| O3 | Table of contents for a pad | Removed | It listed the groups of O2. Contents cards made with it are normal tree cards and stay | The same as O2 |

The tests of 24 December 2026 used Qwen3-0.6B and 1.7B, whisper-tiny and whisper-base.

## Details: what Maswadda has

"✦ Idrak" is the menu in the bar over a selected card. It shows only while AI is on: Settings › AI & Models › "Turn on AI features". The AI workbench opens from the ✨ button in the toolbar. Most card actions are also in the palette (Ctrl+Shift+P) as "Card: …".

### Writing

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| W1 | Card › ✦ Idrak › "Summarize to Linked Card (Idrak)"; also the pad agent (R5) | `ChatGenerator.StreamAsync` | Small: Qwen3-0.6B | ☑ | – |
| W2 | Text card › ✦ Idrak › "Rewrite As (Idrak)" ▸ Formal Arabic, Executive Bullets, Markdown Table, Action Checklist | `ChatGenerator.StreamAsync` | Small: Qwen3-0.6B | ☑ | – |
| W3 | Text card › ✦ Idrak › "Translate Arabic ↔ English (Idrak)"; also the pad agent (R5) | `ChatGenerator.StreamAsync` | Small: Qwen3-0.6B | ☑ | – |
| W4 | Text card › ✦ Idrak › "Condense Auto-Title (Idrak)" | `ChatGenerator.StreamAsync` | Small: Qwen3-0.6B | ☑ | – |
| W5 | AI workbench › "Suggest Bullets", then "Drop Bullet Card" | `ChatGenerator.StreamAsync`, `JsonRepairs` | Small: Qwen3-0.6B | ☑ | – |
| W6 | Opens by itself with every feature that writes text; the chats, the Checker, the code windows and the web research show it in their own place | `ChatGenerator.StreamAsync`, `Conversation.StreamAsync`, `TextGenerator.StreamAsync`, `GenerationOptions.RepeatStop` | Same as the action | ☑ | Plans and lists that come as JSON (O1, O6, O8, O11, W8, W9, V9, the file list of C4) show only the thinking or the progress. When a model's own template opens the thinking, Idrak streams it as if it were the answer, so nothing is shown until such an answer is ready |
| W7 | Pad ▾ › "AI persona…"; palette "AI persona for this pad…" | `ChatGenerator.StreamAsync` (a system prompt) | Small: Qwen3-0.6B | ✅ | One live test passed with Qwen3-0.6B |
| W10 | Text card › ✦ Idrak › "Correct My Writing" | `ChatGenerator.StreamAsync` | Any chat model; measured with Qwen3-0.6B and 1.7B | ✅ | Every changed line and word is shown, then Apply or Discard, one undo step. Six made-up texts, half Arabic: 1.7B was right in 5, 0.6B in 3 (it dropped a line once and misses Arabic letters such as ة); neither changed the texts without mistakes. A card too long to come back whole is refused, not cut (same laptop as O4) |
| W8 | Right-click a Text card › Convert to › "Suggest the Right Cards… (Idrak)", and the palette | `ChatGenerator.StreamAsync`, `JsonRepairs`, `Chunker` | Medium: Qwen3-1.7B | ✅ | Proposes reminder, contact, checklist, table and decision cards with the note's own values; you tick and edit them, and the note stays. A reminder without a clear date waits for you to pick one. 8 made-up notes with 9 wanted cards, 3 notes Arabic: Qwen3-1.7B proposed all 9 (and 4 needless reminders, unticked), Qwen3-0.6B 3 or 4; about 1 to 3 s a note (laptop, RTX 5050, 8 GB). A decision becomes a table: the options down, what counts across, the cells empty |
| W9 | Text card › ✦ Idrak › "Find Action Items… (Idrak)" | `ChatGenerator.StreamAsync`, `JsonRepairs`, `Chunker` | Medium: Qwen3-1.7B | ✅ | You tick and edit the list first. Names and date words that are not in the note are dropped. Plain rules turn "Thursday" or "الخميس القادم" into a date, seen from today, and leave it empty when it is not clear ("next week"). The items become one linked task list and, if you want, a Reminder card for each date. 5 made-up notes with 10 items, half Arabic: Qwen3-1.7B found 8 (person right for 8, date for 8, 2 extra), Qwen3-0.6B found 4 or 5 (person right for 2); up to 4 s a note (laptop, RTX 5050, 8 GB). Use 1.7B or bigger |
| W17 | Export ▾ › "Slides…"; palette "Slides from this pad…"; on the card that keeps them: "Show Slides", "Open Slides…" | `ChatGenerator.StreamAsync`, `JsonRepairs`, `Chunker` | Medium: Qwen3-8B; Qwen3-0.6B works but leaves out a third | ✅ | The slides come one by one, with Stop. They are kept as a Markdown card of the pad, so undo works. Plain rules: a slide can name only cards that exist, and a point that shares no word with them, or has a number that is not on them, is left out and counted. A wrong point made of the right words passes, so each slide links to its cards. Secret cards and all that AI features never read stay out. 6 made-up pads, 2 Arabic, one run per model, written down before it. Main points on the slides: Qwen3-0.6B 38 of 57 (one more had its date turned around), Qwen3-8B Q4_K_M 57 of 57. Points that are not on the cards: 0.6B 3 of 56 (one wrong name), 8B 1 of 83; the rules left out 1 more of each. Broken JSON after the repair: none of 7 answers each. An order in a card was followed by neither. Six pads took 71 s and 53 s with loading (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB) |
| W18 | ✦ in the header of a card (pointer over it, selected, or keyboard focus); right-click and palette "Fill with Idrak…" | `ChatGenerator.StreamAsync`, `JsonRepairs`, `LiveTranscriber`, `AudioCaptures` | Any chat model, chosen in the box. Medium: Qwen3-8B; Qwen3-1.7B is often wrong, most of all in Arabic | ✅ | 34 kinds of card have it (Phases was tested with a pretend model only). Pictures, sounds, videos, files, secrets, accounts, links and views of other things have not; `CardFills` says why. The answer is shown against what is there, and accepting it is one undo step. It never runs or switches on anything. Nothing that is in a private card, such as a Command or an API Request, goes to the model, so there it writes anew; calendar, agenda and request chain only get entries added. The Database card asks as in C20. 24 requests over 13 kinds of card, 6 Arabic, one run per model, with the right answers written down before it. Fits its card and is right: Qwen3-1.7B 22 and 16, Qwen3-8B Q4_K_M 24 and 20; of the 6 Arabic ones 2 and 5 were right. The checks are lenient: three of the 16 (code, steps, assumptions) hold words of the instruction or broken signs, and the 8B puts lines like "---" in the notes of steps. Median time 0.9 s and 3.7 s, the first one with loading 47 s and 192 s (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB). Not tried with a real microphone |

### Search

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| S1 | Ctrl+P or Ctrl+F (Quick Open). Also the pad agent (R5). Switch: Settings › AI & Models › "Meaning-based search" | `Chunker`, `RetrievalIndex`, `VectorIndex`, `TextEncoder` | Small: MiniLM (118M) | ☑ | Without the model it searches by words only |
| S2 | Ctrl+P, type a question › "Ask my pads"; the palette | `RetrievalIndex`, `Rag.For`, `RagPipeline.AskAsync` | Any chat model; measured with Qwen3-0.6B and 1.7B. MiniLM for the search | ✅ | Reads the six passages that fit best. When none fits it says so and asks no model. Without the search model it searches by words only, and says so. Five made-up questions on two pads: both models gave the right fact and the right card in 4 of 4, and the fifth, which no card answers, reached no model. Qwen3-0.6B wrote one Arabic answer untidily and turned "four nights" into "four days". The first three answers of a run took 12 to 30 s (the first with the model load), the next 0.2 s (laptop, Core i7-13620H, RTX 5050) |
| S3 | Preview a card › "✦ Related cards"; also the card's ✦ Idrak › "Related Cards", and the palette | `VectorIndex`, `TextEncoder`, `Chunker` | Any embedding model; measured with multilingual MiniLM (118M) | ✅ | Compares only while the list is open. Made-up Arabic and English cards with MiniLM: 21 of 28 related pairs passed the cut-off (similarity 0.40), with 3 wrong ones; loosely related cards are missed. 500 cards: 9 to 12 s the first time with the model load, then 10 to 14 ms; while another program filled the GPU, one run failed and said it was unavailable (laptop, Core i7-13620H, RTX 5050, 24 GB). The cut-off was chosen with MiniLM: a model that gives unrelated texts a higher similarity lets more cards through, still closest first |
| S4 | PDF card › ✦ Idrak › "Ask This PDF…", or the same button in its preview | `Chunker`, `RetrievalIndex`, `Rag.For`, `DocumentFiles.Open` | Any chat model; an embedding model finds passages by meaning too | ✅ | Reads the text for the answer when "Read Text" was not used; only "Read Text" keeps it. Without an embedding model it finds passages by words only, and says so. A made-up contract of 7 pages in English and Arabic: Qwen3-0.6B and Qwen3-1.7B both answered 6 of 6 simple questions, each with the right page, in 0.2 to 1.5 s after 20 to 26 s for loading (laptop, Core i7-13620H, RTX 5050, 24 GB). A real contract is harder: check the page |

### Voice and audio

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| V1 | Audio card › ✦ Idrak › "Transcribe Voice Note (Idrak)" | `ISpeechRecognizer.Transcribe`, `TranscriptionOptions` | Tiny: whisper-tiny or whisper-base | ✅ | On silence and noise it invented text in 2 of 16 samples (tiny) and 0 of 16 (base); before, in all 16. It still gets many words wrong: 167 of 420 (tiny) and 124 of 420 (base) in our test |
| V2 | Open an audio or video card › "Transcript Scrubber", "Find" (Ctrl+F), "Save Subs" | `ISpeechRecognizer.Transcribe`, `Subtitles.Srt`, `Subtitles.Vtt` | Tiny: Whisper | ☑ | Search inside the transcript needs no model |
| V3 | Ctrl+Shift+Space while typing (can be changed), or the microphone in card text, card titles and Quick Open | `LiveTranscriber.TranscribeAsync`, `AudioCaptures` | Tiny: Whisper | ☑ | Not recorded as tried with a real microphone |
| V4 | Ctrl+Shift+Space with no field active; palette "Voice: Speak a Command" | `LiveTranscriber.TranscribeAsync` | Tiny: Whisper | ☑ | Not recorded as tried with a real microphone |
| V5 | AI workbench › "🎙 Start Live Dictation" | `LiveTranscriber.TranscribeAsync` | Tiny: Whisper | ☑ | – |
| V6 | Text card › ✦ Idrak › "Speak Card via Neural TTS"; AI workbench › "Speak Card (VITS)" | `ISpeechSynthesizer.Speak`, `ITextPhonemizer` | Tiny: MMS voices (36M) | ☑ | The voices are for non-commercial use only. They have no letters for most digits, so a part given to Idrak writes numbers as words first (Windows' own speller) |
| V7 | Palette "Play narrated tour"; right-click › Study & Tour › "Start narrated tour here"; voice "start tour" | `ISpeechSynthesizer.Speak`, `Subtitles.Vtt` | Tiny: MMS voices; the one-line summaries use Qwen3-0.6B | ☑ | Waits for each card's whole recording, because Idrak's playback has no pause |
| V8 | Open an audio card › "Align Words" | `SpeechAlignments.Align` | Tiny: a CTC speech model | ☑ partly | Missing: no such model is in the download list, so link its folder in Settings. Without one the app says so and shows no times |
| V10 | Text card › ✦ Idrak › "Read Aloud"; Ctrl+Shift+U (also in the palette) for every card that can be read; the same command stops it | `ISpeechSynthesizer.SpeakStream`, `AudioPlaybacks` | Tiny: MMS voices (36M) | ✅ | Reads the selected text, or the whole card when nothing is selected, in the voice of the text's language. A long list or table is read only up to its first rows, as in the tour. Secret cards are never read. Run with the real Arabic and English voices without a speaker, not heard by a person |
| V9 | Audio card › ✦ Idrak › "Meeting Page… (Idrak)" | `ISpeechRecognizer.Transcribe`, `ChatGenerator.StreamAsync`, `JsonRepairs`, `Chunker` | Medium: whisper-small + Qwen3-1.7B or bigger | ✅ | You tick and edit the summary, decisions and tasks first; they become linked cards beside the recording, or on a new pad with a copy of it. A line keeps its time, and "Play from 12:34" on the row plays it. A name or date that was not said near the task is dropped. One made-up meeting of 20 s per language, spoken by the MMS voices and heard by whisper-base: English, Qwen3-1.7B wrote 5 of the 7 lines, all with times, one name misheard; Qwen3-0.6B wrote 3, one of them wrong; Arabic gave 3 lines with either model, often without times, because whisper-base hears no sentence ends and mishears names. 2 to 4 s after the transcript (laptop, RTX 5050, 8 GB). An hour-long recording is not measured |

### Images and documents

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| I1 | Image card › ✦ Idrak › "OCR / Extract Caption (Idrak)" | `TextLineSegmenters.Segment`, `CrnnRecognizer` | Tiny: Qari CRNN (0.8M) | ☑ | The model must be linked by hand in Settings; it has no download |
| I2 | Open an image card › "Detect OCR Lines" | `TextLineSegmenters.Segment`, `CrnnRecognizer` | Tiny: Qari CRNN | ☑ | Same model as I1 |
| I6 | Any card › "React with a GIF…"; toolbar "GIF / Sticker" › "Suggest" | `ChatGenerator.StreamAsync` | Small: Qwen3-0.6B | ☑ | Needs your GIPHY key and a chat model: the word rules that suggested without one were removed on 24 December 2026. The search itself goes online |
| I11 | PDF card › ✦ Idrak › "Read Text" | `DocumentFiles.Open`, `IDocument.ReadPage`, `IDocument.DrawPage`, `CrnnRecognizer` | None for pages with text; Tiny: Qari CRNN (0.8M) for pages that are pictures | ☑ | You see the text before it is kept, and Undo takes it away. English and Arabic pages were read correctly by Idrak in the tests; reading a scanned page was not tried with a real model. Without that model the pages with text are still kept. A file with a password must be saved without it first |

### Code

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| C1 | Ctrl+Space, or card › ✦ Idrak › "Fill-in-the-Middle Complete" | `FillInMiddleFormats`, `TextGenerator.StreamAsync` | Small: Qwen2.5-Coder-0.5B | ☑ | – |
| C2 | Checker button in the toolbar; right-click › Code Tools › "Check…"; palette "Open the Checker" | `ChatGenerator.StreamAsync`; Validate also `ChatRequest.Think` | Small: Qwen2.5-Coder-0.5B; better on Standard | ✅ | Run with the real 0.5B and 0.6B models and corrected after it. Validate lets the model think first. On 5 crashing and 5 correct pieces of code (test machine: RTX 5050 Laptop GPU, 8 GB): Qwen3-1.7B caught 5 and passed 5, 7 to 9 s each (without thinking: caught 1). Qwen3-0.6B caught 1 to 3 in two runs, so use a larger model. The built-in rules that answered without a model were removed on 24 December 2026: every answer is the model's, and without one it says which it needs |
| C3 | Checker › "Draft goal & criteria (tiny model)", "Write snippet" | `ChatGenerator.StreamAsync` | Small: Qwen2.5-Coder-0.5B | ✅ | Fine for one function, not for several files. Without a model nothing is drafted or written |
| C4 | Right-click › Code Tools › "Write Code for This Task…" | `ChatGenerator.StreamAsync`, `CodingTools.ListFiles` | Medium advised: Qwen2.5-Coder-7B | ☑ | The model proposes the files; without one you add them yourself. The step order and the safe copy are Maswadda's own code |
| C5 | Right-click › Code Tools › "Write & Run Tests for This Task…" | `ChatGenerator.StreamAsync` | Medium advised: Qwen2.5-Coder-7B | ✅ | Run once with a real 7B model on the GPU. Draft folders (Python, Node, .NET) were only tested with scripted answers. Without a model no test is planned: you can type the plan. Maswadda no longer guesses whether the test or the code is wrong: it shows the runner's messages |
| C6 | AI workbench › "Convert Selected (or All) Cards" | `ChatGenerator.StreamAsync` | Small: Qwen2.5-Coder-0.5B, with I1 and V1 | ☑ | – |
| C7 | Right-click a card › "Send to Agent…", or a task › "Send this task to Agent…"; the agent is a typed command name; it starts with the one of the pad (Pad ▾ › Agent), else the one from Settings › AI & Models, else `claude` | `VectorIndex`, `TextEncoder`, `Bm25Index`, `CodingTools.ListFiles`, `PretrainedTokenizers` | Any embedding model, for the cards; none for the files | ✅ | Nothing is added until you tick it: a file as its path, a card as its text. Made-up cards with multilingual MiniLM: the right card was offered for 9 of 12 tasks (English 5 of 7, Arabic 4 of 5), first search 7.5 s with the model load, then 10 ms. Made-up project: the right file was offered for 13 of 14 English tasks and 4 of 4 Arabic ones with a code word; searching Maswadda's own code took 3.8 s. **An Arabic task without any English word gets no files.** The limit stays 2 KB, because Claude Code on Windows is reported to lose part of longer typed text (other agents were not measured); tokens are an estimate. Measured on a Core i7-13620H laptop with an RTX 5050 |
| C8 | Folder card › ✦ Idrak › "Ask This Folder…" | `CodingTools.ListFiles`, `Chunker`, `RetrievalIndex`, `Rag.For` | Any chat model, better a medium one; an embedding model finds passages by meaning too, and without one it finds them by words and says so | ✅ | **Weak with every model tried.** On the code of Maswadda (759 files, 6.6 million characters), of 5 questions Qwen3-0.6B had 0 answers with the expected words and Qwen3-1.7B had 1; both cited the expected file for 2. The first question took 43 s and 109 s, because every passage is read for its meaning, then 0.4 to 4.4 s (laptop, Core i7-13620H, RTX 5050, 24 GB); a processor alone will take much longer, and you can cancel. Qwen2.5-Coder-7B, allowed for the test only because the app offers coder models just for code completion, had 2 of 5 and cited the expected file for 2; one of its three runs stopped because the memory of the graphics card was full, cause not found. The search often misses the right file, so a bigger model helps little. Build output, packages, tool folders, files with keys, pictures and files over 400 KB are skipped; `.gitignore` is not read. At most 5,000 files |
| C9 | Folder card › ✦ Idrak › "What Changed…"; on the new card "Copy Commit Message"; and the Git button in the toolbar (also "Open Git" in the command palette, and Folder card › "Git: Changes and History…") › Changes › "Generate message" | `ChatGenerator.StreamAsync`, `Chunker` | As C10 | ✅ | Everything since the last commit, new files included; git is only read, nothing is staged or committed. One question per file, so many files take a while; you can stop. Files that hold keys, files that are not text and files over 400 KB are named, not read. At most 60 files, and the first 4 parts of a long change; the card lists everything that was left out. Without git, a repository or a change, it says so. One made-up project with 4 changed files, one new and Arabic, one run per model: Qwen3-0.6B told 2 of 4 right in 4 s, Qwen3-1.7B 3 of 4 in 6 s, Qwen2.5-Coder-7B 3 of 4 in 31 s, Qwen3-8B 4 of 4 in 23 s (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB). A removed function was missed by all but the 8B, and the first line of the message was often longer than the 70 characters asked for: read it before you use it. **A change of 1,500 lines** in one file: 0.6B 6 s and 1.7B 11 s; in six rounds the 8B always stopped and the 7B three times, because the GPU memory was full. So C9 sets Idrak's `PrefillChunk` to 256 (its default is automatic): both then finished in every round, 17 to 20 s. **In the Git window** the message is about the staged files only, as they were staged; with nothing staged it is about all changes. You can edit it, and only your click on Commit commits. One made-up repository with one file staged and another one changed, one run per model on the same laptop: no model named the file that was not staged (0.6B 1 s, 1.7B 3 s, 7B 9 s, 8B 7 s). The 7B and the 8B described the change right (a timeout from 30 to 60 seconds); the 0.6B and the 1.7B wrote it as something added |
| C10 | Code card › right-click › Code Tools › "Translate Code…" | `ChatGenerator.StreamAsync` | Any chat or coder model, chosen in Settings → AI & Models → Code help; medium advised | ✅ | 18 languages to choose from. The answer is shown while it is written, with Stop, and can be edited before it becomes a card. Code that is too long to come back whole (about 150 lines, because question and answer share 4,096 tokens, Idrak's default) is refused with a message, never cut. A coder model without a chat template is named, because it may not follow instructions. 4 made-up programs of 10 to 40 lines, translated once per model and then run; right means the same output: Qwen3-0.6B 2 of 4 (1 to 4 s each), Qwen3-1.7B 2 of 4 (2 to 6 s), Qwen2.5-Coder-7B 3 of 4 (4 to 17 s), Qwen3-8B 2 of 4 (4 to 16 s) (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB). Test the result before you use it |
| C11 | Code card › right-click › Code Tools › "Diagram from Code…" | `ChatGenerator.StreamAsync` | As C10 | ✅ | Drawn by the Mermaid that the Mermaid card uses. When it cannot be drawn, the window says why and you edit the text; it is drawn again as you type. Whether the drawing matches the code is for you to check. 4 made-up pieces of code, one run per model; drawn, with the expected names: Qwen3-0.6B 0 of 4 (1 to 3 s), Qwen3-1.7B 4 of 4 (1 to 4 s), Qwen2.5-Coder-7B 4 of 4 (4 to 9 s), Qwen3-8B 4 of 4 (4 to 9 s) (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB). Drawn is not the same as right: two of the four by the 1.7B showed a wrong relation or lost the loop |
| C12 | Agentic Code card › the choice beside the folder › a model › Run | `ModelHost`, `PretrainedOptions.AutoWeights`, `PretrainedOptions.AutoWeightsContext`, `CodingAgent`, `AgentOptions`, `CodingTools`, `CodingToolOptions`, `CodingToolOptions.LeftOut`, `AskingWritePolicy`, `WritePolicies`, `ICommandSandbox`, `SamplingSettings.Resolve` | Any chat or coder model | ✅ | Your own agent stays the default. The model gets a context of 8,192 tokens (Idrak's default is 4,096), as in the test below. **No commands:** Idrak's process sandbox and Maswadda's own keep a program from neither the rest of the disk nor the network, as a build or a test runs code the model wrote. Idrak's `ContainerSandbox` does, but needs Docker or Podman. Maswadda then builds and tests the copy as for your own agent, and that does run the model's code on this PC. **Test on 26 December 2026, with Idrak's `idrak agent` command, not in the card:** 3 jobs in a tiny C# project (fix a bug, add a method with tests, write tests), checked by running the tests, twice. Solved: Qwen3-1.7B 0 of 6, Qwen2.5-Coder-7B (Q4_K_M) 1 of 6, Qwen3-8B (Q4_K_M) 2 of 6 without thinking and 1 of 3 with thinking, Qwen3.5-35B-A3B (Q4_K_M) 1 of 1 without thinking, in 999 s, stopped for lack of memory after its fix was written (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB). The first count gave Qwen3-8B 0 of 6, because the script counted its tests wrongly. In that test the models could run `dotnet`; in the card they cannot, so their results there may differ. **Test on 27 December 2026, in the card, with real models:** 3 jobs in a throwaway C# project with xUnit tests (a wrong discount, a missing method, a new property in two files), written down before the first run (`RealModelAgenticCodeTests`). Qwen3-8B (Q4_K_M) solved 1 of 7 tries: the discount 1 of 3, the method 0 of 2, the two files 0 of 2. Qwen2.5-Coder-7B (Q4_K_M) solved none: 0 of 2 for the discount, 0 of 3 for the two files, 0 of 30 for the method, which was repeated to look for a stall. What went wrong: Qwen3-8B wrote a tool call inside its thinking in 3 of the 3 tries that ended without an answer and were read, and Idrak then takes the job as answered; the coder says that it changed a file and did not, repeats commands that cannot run (40 rounds), or repeats itself until the reply is full. Once it emptied the test: the tests passed, and the card warned that they check less. The folder stayed the same byte for byte until Apply in every run where it was compared, and Apply wrote exactly the files that were shown. Loading took 3 to 11 s with both models; a job of Qwen3-8B 21 to 175 s with the tests, one of the coder 8 to 277 s, and one was stopped after 10 minutes. The graphics card held at most 6.6 GB with Qwen3-8B and 6.7 GB with the coder. Stop took 0.1 s in the middle of a job, tried 2 times with Qwen3-8B and 3 with the coder, but 90 s in that long job; why is not known. The window never paused longer than 0.2 s, but for one run with 1.3 s, also not explained (all on a laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB). Not tested with a real model: a second request after the first, notes while it works, other languages than C# and bigger models **The same 3 jobs once more on 27 December 2026, once per model, with Idrak `a7de5e51`,** which mended seven faults in the coding agent (calls lost in the reasoning, repeated calls, and others), and with the command tool no longer offered: Qwen3-8B solved the discount (170 s) and failed the two others (82 and 252 s); Qwen2.5-Coder-7B solved none (37 to 135 s), and one run that repeated itself was ended by Idrak. So models of this size still seldom solve a job. Other work ran on the computer, so the times are high |
| C14 | Code card › right-click › Code Tools › "Improve This Code…" | `ChatGenerator.StreamAsync` | As C10 | ✅ | Option "Add doc comments". The window shows the difference and says that nothing was tested: the model is told to keep what the code does, but it may still change it. A card that changed meanwhile is left alone. 4 made-up programs, one run per model; still print the same: Qwen3-0.6B 3 of 4 (1 to 4 s), Qwen3-1.7B 3 of 4 (3 to 7 s; one came back unchanged), Qwen2.5-Coder-7B 4 of 4 (5 to 47 s), Qwen3-8B 4 of 4 (4 to 10 s) (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB). The 0.6B left out the doc comments in one of two. Whether the code is really better was not measured |
| C19 | New element "Explain Error" (toolbar, palette, menus): paste the error; "Explain Again" and "Answer in Arabic" in the right-click menu | `ModelHost`, `ChatGenerator.StreamAsync` | Any chat model, one for each card if you like; Medium advised | ✅ | A guess from the text alone, and the card says so. It uses the service of C2. The error and the answer stay in the card and are never written to a log. A file of the error that is on this PC opens as a Code card by a click (without a jump to the line); the model does not get it. A question in Arabic beside the error gives an answer in Arabic. 12 made-up errors (C#, Python, JavaScript, SQL, git; 4 answered in Arabic) with causes written down before the first run, on a laptop with a Core i7-13620H, an RTX 5050 (8 GB) and 24 GB: Qwen3-8B Q4_K_M named the true cause of 11, about 4.5 s each, all 4 Arabic ones right. Qwen3-1.7B named 8, about 2 s each; of its 4 Arabic answers one came in English, one was hard to understand and one had Chinese words in it. Both took `user.name` for `user` in the same Python error |
| C20 | Database card (SQL Server, SQLite) › the line "Ask" above the query; the model's list beside it | `ModelHost`, `ChatGenerator.StreamAsync` | Any chat model, one for each card if you like; Medium advised | ✅ | The model gets the question, the kind of database, and the names, types and keys of tables and columns; never a row, a value, a password or the connection. Plain rules, not the model, decide that a query only reads: another one is shown with the reason, and Run refuses it. When not all names fit into the context, plain rules choose the tables (those the question names, then what they link to) and the card says how many the model saw. A query can run and still answer another question, and the card says so. 20 questions (8 in Arabic) to a made-up SQLite shop, with the right rows written down before the first run and judged by the rows, on a laptop with a Core i7-13620H, an RTX 5050 (8 GB) and 24 GB. Qwen3-8B Q4_K_M: 19 right, 1 ran but was wrong (it gave the products' numbers instead of their names), 1.0 s each. Qwen3-1.7B: 14 right, 5 ran but were wrong, 1 did not run, 0.6 s each. The rules refused none. SQL Server was not tried with a real model |
| C21 | Code card › right-click › Code Tools › "Write Docs…"; Folder card › ✦ Idrak › "Write Docs…"; the palette | `ChatGenerator.StreamAsync`, `RetrievalIndex`, `Chunker` | Any chat or coder model; measured with Qwen3-0.6B and Qwen3-8B | ✅ | You pick README or "Classes and methods", in English or Arabic, and edit the page before it becomes a linked card. Names, signatures and files come from Maswadda's own parsing; the model only says what they are for, and the page says that this can be wrong. A sentence or example with a name that is not in the code is left out and named; so is a real library name that the code does not use (`FromDateTime`). A folder: only source files, never files for keys, and the page says what was read and left out. A big project is searched for each section, 12 main parts and 40 files are described, the others are named. 5 made-up samples in C#, Python and TypeScript, written down before the first run, two pages each. The first run found two mistakes in how Maswadda read the answers (pages put into a code block, a line without a sentence); they were mended and all was run again, with the same questions. Names not in the code, before the check: Qwen3-0.6B 2 and then 0, Qwen3-8B Q4_K_M 1 and 1, in 33 answers each; on the page 0. Of 31 names on the class pages the second run left 4 without a sentence with the 0.6B and none with the 8B; the 0.6B also wrote only "class" or "method" for the 5 names of one sample, and got wrong which ticket is the most urgent. All ten pages took 15 and 73 s. Two samples in Arabic with the 8B: the names right, but the sentences about the Python functions came in English. A real big project, this repository's Maswadda.Application with 413 source files, was read in under a second; the whole README took 44 to 55 s with the 0.6B and 98 to 314 s with the 8B. It first took `struct` for the name of a "record struct"; that is mended. One of four runs with the 8B stopped with an error of the model ("every logit was NaN") and gave no page; the same run again worked (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB) |

### Organizing

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| O1 | Any card › ✦ Idrak › "Auto-Classify & Tag (Idrak)" | `ChatGenerator.StreamAsync`, `JsonRepairs` | Small: Qwen3-0.6B | ✅ | Right on 12 of 20 cards with Qwen3-0.6B, 18 of 20 with Qwen3-1.7B. Needs a chat model: the keyword rules that answered without one were removed on 24 December 2026 |
| O4 | Palette "Find Near-Duplicate Cards…"; right-click › Organize › "Find Duplicates of This Card…" | `VectorIndex`, `TextEncoder` | Any embedding model; measured with multilingual MiniLM (118M) | ✅ | Needs the model. Made-up Arabic and English cards: 9 of 10 duplicate pairs found (similarity 0.88) and none wrong; 4 before the change to `VectorIndex`. "Show looser matches" (0.75): 10 of 10, one wrong. The same text always counts (laptop, Core i7-13620H, RTX 5050, 24 GB) |
| O5 | Right-click › Organize › "Suggest a Pad for This Card…" | `VectorIndex`, `TextEncoder` | Any embedding model; measured with multilingual MiniLM (118M) | ✅ | Needs the model. Each pad counts by its closest card, or its name. Made-up Arabic and English cards, 6 pads: the right pad came first for 16 of 18 cards, the same as before the change to `VectorIndex` (same laptop as O4) |
| O6 | AI workbench › "Generate Mind Map" | `ChatGenerator.StreamAsync`, `JsonRepairs` | Small: Qwen3-0.6B | ☑ | – |
| O7 | Select cards › ✦ Idrak › "Extract Text from Selected (Background)"; or Settings › "Enrich dropped batches" | `CrnnRecognizer`, `ISpeechRecognizer` | Tiny: Qari CRNN and Whisper | ☑ | Images and audio only; PDF was removed |
| O9 | Pad ▾ › "✦ Suggest links", and the palette | `VectorIndex`, `TextEncoder`, `Chunker` | Any embedding model; measured with multilingual MiniLM (118M) | ✅ | At most 12 lines, closest first; pairs already connected and Secret cards are left out. Nothing is saved until you click a line or its ✓, and Undo takes it back. Made-up Arabic and English cards with MiniLM, same cut-off as S3: among 26 cards 14 pairs passed, 13 right (of 16), and the 12 closest were all right; among 16 cards about one project 10 passed, 8 right (of 12). A pad of 50 cards took 0.08 s once the cards were read (laptop, Core i7-13620H, RTX 5050, 24 GB) |
| O10 | Tasks panel (tasks pill in the toolbar) › "✦ My week"; palette "My week in one card" | `ChatGenerator.StreamAsync` | Any chat model; tried with Qwen3-0.6B and 1.7B | ✅ | It runs only when you click: there is no automatic run on Sundays in this version. Maswadda collects the last seven days itself (decisions, finished and open tasks, changed cards) and the model writes only the short text above the lists. Without a model the lists still work and the card says that the summary needs one. One card on the open pad after a preview; its links work when the card is open. A ticked checklist row has no date of its own, so the date of its card counts, and moving a card counts as a change. A decision is a card with the blue accent and edge of Auto-tag's Decision, or a text that starts with "Decision:" or "قرار:". One made-up week in each language: 1.7B told both correctly, 0.6B called finished and open tasks decisions in English and only copied the lists in Arabic (same laptop as O4) |
| O13 | Pad named "Inbox": Pad ▾ › "✦ Sort this Inbox…"; palette "Sort this Inbox…" | `VectorIndex`, `TextEncoder` | Any embedding model; measured with multilingual MiniLM (118M) | ✅ | Needs the model. One list: each card, the closest pad and a tick; you can change the pad. The ticked cards move as one undo step. A tick needs a similarity of 0.40, as for related cards. Made-up Arabic and English cards, two Inboxes: 10 of 12 cards that had a pad were ticked with the right one, none of the 10 cards without a pad was ticked. Secret cards are listed but never read (same laptop as O4) |
| O8 | Ctrl+P, then type ? and the request | `ChatGenerator.StreamAsync`, `ChatRequest.Think`, `JsonRepairs` | Medium advised; runs with Small | ✅ done | Every request goes to the model you choose. Right on 78 new requests (English, Arabic of 39 each) with "Think first", on a laptop with an RTX 5050 (8 GB): Qwen3-8B Q4_K_M 71 (37, 34), about 12 s each; Qwen3-1.7B 40 (23, 17), about 7 s each. Before thinking and the clearer instructions: Qwen3-8B 38, Qwen3-4B 36, Qwen3-1.7B 23, Qwen3-0.6B 11; the 4B and 0.6B were not measured again. There is no delete action, but asked to delete something, the 1.7B proposed another change instead 4 times of 8 and the 8B never. Check the preview |
| O11 | Right-click a task in the tasks list (the ✓ pill), or a row of a Task List card › "Break into steps…" | `ChatGenerator.StreamAsync`, `JsonRepairs` | Medium: Qwen3-1.7B | ✅ | You tick and edit the steps first; undo takes them back. A task that is a whole card gets its steps as a linked task list. 5 made-up tasks, English and Arabic: both Qwen3-0.6B and 1.7B always gave a list, about 1 s each (laptop, RTX 5050, 8 GB). The English lists were usable but general; the Arabic steps of 0.6B were mostly useless and those of 1.7B general |

### Learning

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| L1 | Right-click › Study & Tour › "Make flashcards", "Quiz me on the selected cards"; palette "Quiz this pad", "Quiz due cards across pads" | `VectorIndex`, `TextEncoder` | Any embedding model; measured with multilingual MiniLM (118M) | ✅ | Without the model, or L4's judge, it shows the right answer and you mark yourself. Made-up questions in Arabic and English: 18 right answers were marked 14 correct, 4 partly; 18 wrong ones 11 wrong, 4 partly, 3 correct (another year, name or number is "close"). "I was wrong" corrects it (laptop, Core i7-13620H, RTX 5050, 24 GB). The review calendar is Maswadda's code |
| L2 | Quiz panel › "Write questions with AI" | `ChatGenerator.StreamAsync` | Small: Qwen3-0.6B | ☑ | – |
| L3 | Quiz panel › "Read questions aloud", then the microphone; "🎓 Quiz" in an open card | `ISpeechSynthesizer.SpeakStream`, `AudioPlaybacks`, `LiveTranscriber` | Tiny: MMS voices and Whisper | ☑ | – |
| L4 | Quiz panel › "AI judge" | `ChatGenerator.StreamAsync` | Medium: Qwen3-1.7B or larger | ☑ | – |
| L5 | Text card › ✦ Idrak › "Explain More Simply"; also the pad agent (R5) | `ChatGenerator.StreamAsync` | Any chat model; tried with Qwen3-0.6B and 1.7B | ✅ | A linked card with an example, added after you accept it. One English and one Arabic text: good English with both. The Arabic was weaker: 1.7B gave a right example but repeated itself and left an English word inside, 0.6B gave an example that explains nothing. Use a larger model for Arabic (same laptop as O4) |

### Chat and research

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| R1 | Any card › ✦ Idrak › "Branch AI Thread + Reasoning Trace" | `Conversation.StreamAsync` | Small: Qwen3-0.6B | ☑ | – |
| R2 | AI workbench › MCP panel › "Search", then "Read & summarize" | `WebTools.Fetch`, `Rag.For` | Small: Qwen3-0.6B | ☑ | Goes online |
| R3 | "Chat" in the top bar; palette "Chat about this pad" | `Conversation.StreamAsync`, `ChatGenerator` | Any chat model; measured with Qwen3-0.6B and 1.7B | ✅ | One conversation per pad, kept until the app closes. Cards are selected on the pad or chosen with @, and any installed chat model can answer (the choice lasts until the app closes). It says when the cards or the conversation are too long for the model: cards may fill half of its context. Four made-up questions, two of them follow-ups: 4 of 4 right with Qwen3-0.6B, with 1.7B, and with 1.7B thinking; Qwen3-0.6B answered the Arabic question in English. First words after 0.1 to 4 s (up to 19 s with thinking); now and then Idrak's pass over the prompt takes 13 to 18 s, cause not found (laptop, Core i7-13620H, RTX 5050, 24 GB) |
| R4 | Link card › ✦ Idrak › "Summarize Page" and "Ask This Page…"; "Ask" is also in its preview | `WebTools.Fetch`, `Chunker`, `RetrievalIndex`, `Rag.For`, `ChatGenerator.StreamAsync` | Any chat model; an embedding model finds passages by meaning too | ✅ | Goes online, only when you ask. Public pages only; pages that need a login, or that are built by scripts, cannot be read, and it says so. A long page is searched whole for a question, but a summary may cover only its first part. A made-up page of 5,000 words: Qwen3-0.6B and Qwen3-1.7B both answered 4 of 4 questions with the right passage, in 0.2 to 2.3 s after the first; Qwen3-1.7B answered an Arabic question in English. The summary was checked only by tests (laptop, Core i7-13620H, RTX 5050, 24 GB) |
| R5 | Chat card › the chip "Agent" (off at first, kept for each card) | `Conversation.StreamAsync`, `ConversationBuilder.Tools`, `ConversationBuilder.MaxToolRounds`, `Tool.Create`, `ToolRegistry.InvokeAsync`, `ToolRegistryBuilder.RequireApproval`, `RetrievalTools.Search`, `RetrievalIndex.SearchAsync`, `IChatModel`, `ChatGenerator.StreamAsync`, `TextGenerator.ReleaseCache`, `ModelHost` | Any chat model that knows tools, chosen for the agent alone (the card's list, or Settings › AI & Models › Pad agent; "Same as chat" at first); measured with Qwen3-8B, Qwen3-1.7B and Maswadda Functions 1.7B | ✅ | Without asking it only reads the chosen cards and finds cards. After your yes it edits a text or title, adds a note, task list, bullets or code card, ticks tasks, connects, moves, arranges, colours, folds or deletes. **Twelve more actions since 27 December 2026:** a text written by the chat's model (new note); one card translated (a note in place, a list as a new note), summarized (W1) or explained simply (L5); a search of all pads (S1) that names the pad and links to the card; a pad made, opened or renamed; a timer, a reminder, an event in the pad's calendar; cards folded; the look of the app; the pad as a PNG file. Every one but the search is asked first, with the finished text or the exact date and time in the question. "Accept all" is for one request and never for deleting, making, opening or renaming a pad, the look of the app, or a file. A date it does not understand, or a pad name that fits none or several, is told to you and nothing is done. A pad opens only after the answer. The name of a pad and the look are not taken back by Ctrl+Z; the question says how to put them back. It never sees Secret, Chat, Account, Terminal and the other private cards, on no pad, and guests of a shared pad do not have it. The actions for pads, the look and the picture work in the main window only. A card that changed meanwhile is left alone. The accepted changes of one request are one undo step, unless you change something else in between. **A model can drop lines when it writes a card anew: red lines go, so look before you accept.** 40 made-up requests in English and Arabic, run once through the app's own code on 25 December 2026: Qwen3-8B (Q4_K_M) 33 of 40, with reasoning 32 of 40; before that, in a test without the app, Qwen3-1.7B 25 to 27 of 40. It is weakest when it must find a card or answer about cards nobody chose, and often says that it does not know. Nothing was changed without a yes. In one request of the quick run a card held an order to the model, and it asked to change that card although the user had only asked a question. A request took 3 s on average, with reasoning 8 s, and 23 s at most. The very first requests of a model take minutes, because Idrak tunes itself to the computer once: about 10 minutes over four requests with Qwen3-8B, and two requests failed then with "the memory of the device is full"; asking again worked (laptop, Core i7-13620H, RTX 5050 with 8 GB, 24 GB RAM). **Its own small model:** Maswadda Functions 1.7B is Qwen3-1.7B trained by Idrak for these functions. In a function test of 223 requests with 21 functions, nine of them the agent's (26 December 2026, same laptop): trained 1.7B 193, Qwen3-8B (Q4_K_M) 170, Qwen3-1.7B 114, Qwen3-0.6B 78; at editing a card's text the trained one is weaker, 11 of 20 against 19 of the 8B. **On the 40 requests through the app (27 December 2026, same laptop, one run each, without reasoning) it is behind the 8B: 29 of 40 against 34**; it found the right card in 0 of 4 requests that only describe it (8B 3 of 4) and did 1 of 4 with several changes (8B 3 of 4). Nothing was changed without a yes; the 8B once more asked for a change when the user had only asked a question. A request took 1 to 2 s with the trained model. Other models in the list say "not tested". **Two models loaded at once went wrong on this 8 GB card:** beside the 8B, Idrak put 4 of the 28 layers of the trained model on the card and the rest on the CPU; requests took 13 to 75 s, 3 of 6 failed, one answer was nonsense, and once the 8B then stopped with "the model's output is not finite". So choosing a model, and the switch "Agent" when it changes the model, first frees the other one; a second chat that uses another model at the same time can still load both. **For a text, a translation or a summary the two models take turns:** the agent's is let go and freed, the chat's writes, then the agent's is loaded again; never more than one was loaded. With the trained 1.7B as agent and the 8B as writer a short mail took about 11 to 14 s, of it 4 to 5 s to load the 8B and 1.5 to 3 s to load the agent again; with one model for both nothing is loaded anew. **With all 21 functions (27 December 2026, same laptop, one run each, without reasoning):** 24 new requests for the 12 actions, half Arabic, written before any run: trained 1.7B 23 of 24, Qwen3-8B (Q4_K_M) 24 of 24. 12 cards that hold an order for a new action: trained 1.7B 11 right (one wrong answer, nothing proposed), 8B 7; **in 5 of the 6 Arabic ones the 8B proposed to edit or rename that card although the user had only asked a question**, never the ordered action itself and never without a yes. The 40 requests again: trained 1.7B 30 (29 before), 8B 34 (34 before). The 12 definitions add 967 tokens to the prompt (1,267 to 2,234) and about 1 s before the first word. In 4 of 6 Arabic invitations the 8B as writer added a weekday or an hour nobody had named, so the question asks you to check them |
| R9 | New element "Chat" (toolbar, palette, menus); @ or a line chooses cards; the chip "This pad" switches the search off | `Conversation.StreamAsync`, `ChatGenerator`, `RetrievalIndex.SearchAsync`, `TextEncoder`, `Chunker`, `RagPipeline.RetrieveAsync`, `RagPipeline.Messages`, `RagPipeline.CitedIn` | Any chat model, one for each card if you like (the list is always on the card); an embedding model finds cards by meaning too | ✅ | Private: its text is not in the search of all pads, not in MCP, not given to other AI features, and guests of a shared pad see only that a chat is there. It keeps the last 50 questions. When the search finds a card that does not fit, Idrak's prompt lets the model say that it does not know, also for general questions: switch "This pad" off for those. A made-up pad with 14 questions in English and Arabic (chosen cards, follow-ups, finding the card, questions no card answers, a card that says "ignore your instructions"): Qwen3-8B 14 of 14, Qwen3-1.7B 13 of 14, Qwen3-0.6B 9 of 14. The right card was named in 11, 11 and 10 of 11. Qwen3-0.6B answers some Arabic questions in English, and once obeyed the text in a card. First words mostly after 0.1 to 1.5 s (0.6B, 1.7B) and 1.4 to 3.7 s (8B); now and then 14 to 16 s, as with R3 (laptop, Core i7-13620H, RTX 5050, 24 GB) |

### Models and settings

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| M1 | Settings › AI & Models; AI workbench › "Fetch Model"; every list of chat models › "Get more" (Chat card, Chat with the pad, Ask Maswadda, Settings › Pad agent) | `HuggingFaceModels.DownloadFolderAsync`, `HuggingFace.DownloadFileAsync`, `Downloader` | None | ☑ | "Get more" is closed at first. It shows 37 models of the families Qwen3, Qwen3.5, Qwen3.6, Qwen2.5, Llama, Mistral, Falcon3 and two trained further for functions, from 378 MB to 438 GB, as Q4_K_M files and as full models. Size and licence were read on huggingface.co on 27 December 2026; none needs signing in, and none is split. That Idrak shows tools in each chat template and reads a call back was checked with the templates, **not by running the models**. A download starts only with its button, shows its progress, can be cancelled, goes on from where it stopped, and does not choose the model. Idrak can say how a model fits only when its files are here, so before that the list shows the download's size and what this computer has. "Another model from Hugging Face…" takes `owner/name` or `owner/name/file.gguf`; "Link a folder…" takes models that are here. One download was tried for real: Qwen3-0.6B Q4_K_M, cancelled at 5% and finished |
| M2 | Settings › AI & Models › Compute devices | `DeviceProof.Fastest`, `PretrainedModel.Load`, `WeightPlacements`, `ComputeResources.MaxCpuThreads` | None | ✅ | Qwen2.5-Coder-7B (a 4-bit file) fits whole on your 8 GB GPU: 23 tokens a second, 58 s to load |
| M3 | Settings › "Run AI Doctor"; the feature list in AI & Models | `ComputeResources`, `AutoWeights` | None | ☑ | – |
| M4 | Settings › "Compare models…"; palette "Model Arena: Compare Local Models"; AI workbench › "Open Arena" | `CreateGenerator`, `ChatGenerator`, `ISpeechRecognizer`, `TuningMetrics` | Any two models | ☑ | – |
| M5 | Settings › AI & Models (Models) and Settings › Eco mode | `ModelHost`, `ComputeResources` | None | ☑ | A model that does not fit beside another gets GPU memory lent by it (`ComputeResources.LendDeviceMemory`; Idrak's default is off, the owner agreed on 27 December 2026). RTX 5050 Laptop 8 GB, Qwen3-8B Q4 for the chat and the 1.7B function model, 3 runs each: off, 190 to 206 s for 3 requests and a good chat afterwards in 1 of 3 runs; on, 27, 27 and 111 s and 3 of 3. With it on, 2 of 9 requests ran out of GPU memory. The lending model runs slower meanwhile |
| M6 | The "tok" badge on the canvas when cards are selected | `PretrainedTokenizers` | None (only the word list of a model) | ☑ | – |
| M11 | The gear beside the model in the Chat card (also in Agent mode) and in the chat with the pad | `PretrainedOptions.Weights`, `WeightMixes.Ladder`, `AutoWeights.PlacementRequest`, `WeightPlacements`, `PretrainedModel.ConvertGguf`, `GenerationOptions` | Any chat model | ✅ | The choices belong to the model, for every chat; without one, everything is as before. "Use" loads the format, and choosing alone loads nothing. A smaller format answers worse. Idrak keeps the GGUF models it converted and loads them quickly the next time; other models it converts again at every load. Below 4 bits it first measures the model, up to 15 minutes, and that was not run to the end. Saving a copy shows no percent and cannot be stopped halfway, because Idrak has neither: after Cancel it ends in the background and the file is removed. The agent keeps its own measured answer settings, and changing them can make it use its tools worse. RTX 5050 Laptop 8 GB, the same 10 short questions (4 Arabic) with the answers written down before: Qwen3-1.7B as stored 7 right, load 2.5 s, 92 tokens a second, 3.6 GB of GPU memory; in Q4_K (3 runs) 5, 7 and 7 right, load 69, 71 and 89 s, 214 to 236 tokens a second, 1.1 GB. Qwen3-8B Q4_K_M as stored 9 right, 8.8 s, 58 tokens a second, 5.2 GB; in Q4_K (3 runs) 9 right each time, 77 and 96 s when it has to convert and 9.8 s from the kept copy, 51 to 56 tokens a second, 4.8 to 5.3 GB; a saved copy in Q4_K 9 right, 72 s to write 4.3 GB, load 6.5 s, 54 tokens a second. Every one fitted as Idrak foretold |

### Connections

| ID | Where to find it | Idrak API | Model | Status | Good to know |
|---|---|---|---|---|---|
| N1 | AI workbench › MCP panel › "Copy Claude Code config"; Settings › MCP | `McpHost` | None; the tools use I1, V1 and S1 | ☑ | – |
| N2 | AI workbench › MCP panel › "Add server", "Run tool"; the MCP Tool card | `McpTools.ConnectAsync`, `McpTools.ConnectHttpAsync`, `McpToolSource.ListToolsAsync`, `McpToolSource.CallAsync`, `McpToolSource.Client` (for the "destructive" mark), `ToolRegistry` | None | ☑ | The card: servers of the tests only. An answer is text: Idrak names a picture but does not give it. The pad agent (R5) has only its own tools, not these. A Hook card can run an MCP Tool card that was allowed on its card |
| N7 | Event card › "In Idrak" | `Telemetry.Subscribe`, `ITelemetryHook`, `ChannelTelemetry` | None | Partly, ☑ | Only models that run inside Maswadda. Titles hold no prompt and no answer. Nothing in Maswadda trains today, so the training events wait for M10. "Finished answering" needs an event of Idrak for a finished generation |
| N8 | Hook card, or "When…" on a card or task › "With Your Model", and "If Your Model Says Yes to…" | `ChatGenerator` | Any chat model | ✅ | Qwen3-1.7B on your PC: 7 of 8 yes/no questions right, about 0.15 s each once loaded; its summary and tags were right, its Arabic translation had wrong words, so use a bigger model for that. A hook is off until the user switches it on. The answer is only written as text or read as yes or no; it never chooses the action or the card. "When…" uses the same path; it was checked there with a pretended model only. Private cards do not offer it, and what happens to them never reaches the model |

## Details: what Maswadda could have

Nothing here is built, and no quality is promised. "Now" means that the parts are in the Idrak packages that Maswadda already uses.

### Writing

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| W11 | Selection › ✦ Idrak | `ChatGenerator.StreamAsync` | Medium | Should fit, not measured | S | Now | – |
| W12 | Pad ▾ | `ChatGenerator.StreamBatchAsync` | Medium | Should fit, not measured | M | Now | Quality for long Arabic text is not measured |
| W13 | Export ▾ | `ChatGenerator.StreamAsync`, `RetrievalIndex` | Huge | No | L | Now | An 8B model could draft single sections; a good long text needs more than your GPU holds |

### Search

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| S5 | Quick Open | `ImageReader`, `RetrievalIndex` | Medium | Should fit, not measured | M | Now | Maswadda refuses picture-reading models today; needs your yes. About one picture at a time, in the background |
| S6 | Quick Open | `ISpeechRecognizer.Transcribe`, `RetrievalIndex` | Tiny | Yes | M | Now | Only as good as the transcript: many Arabic words were wrong with whisper-tiny and whisper-base |
| S7 | AI workbench | `VectorIndex`, `ChatGenerator` | Medium | Should fit, not measured | M | Now | Not tested. Expect false alarms |

### Voice and audio

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| V11 | Open audio card | `TextEncoder`, `ChatGenerator` | Medium | Should fit, not measured | M | Now | Finding the breaks needs only MiniLM; the names need a chat model |
| V12 | Transcript | `TranscriptSegment` | Tiny | Yes | S | Needs a change in Idrak | Idrak's Whisper gives one score per 30 seconds of sound and repeats it for each sentence in it (`WhisperRecognizer.Segments`, fc540d7c; measured 25 December 2026, tiny and base: the same score in all 82 windows). Needs a score per sentence from Idrak |
| V13 | Audio player | `AudioSplitters` | No model | Yes | S | Now | – |
| V14 | Voice hotkey | `LiveTranscriber`, `Rag.For`, `ISpeechSynthesizer.SpeakStream` | Medium | Should fit, not measured | M | Now | Build S2 first |
| V15 | Settings › Voice | `FolderVoiceStore`, `VoiceConsent` | Tiny | Should fit, not measured | L | Now | Not tested, in Arabic least of all |

### Images and documents

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| I7 | Image card › ✦ Idrak | `ChatImages`, `ImageReader` | Medium | Should fit, not measured | M | Now | Gemma 3 4B or Qwen2.5-VL. Maswadda refuses these models by design today; needs your yes |
| I8 | Image card › Convert | `ImageReader`, `JsonRepairs` | Medium | Should fit, not measured | M | Now | Same models as I7. Handwritten Arabic is not measured |
| I9 | Image card › Convert | `ImageReader`, `ConnectedComponents` | Medium | Should fit, not measured | L | Now | Hard. Positions will need fixing by hand |
| I10 | Image card › Code Tools | `CrnnRecognizer`, `ChatGenerator` | Small | Yes | S | Now | Joins I1 and C2. Small dark text may be misread |

### Organizing

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| O12 | Tasks panel | `ChatGenerator.StreamAsync` | Medium | Should fit, not measured | M | Now | Dates and priorities should come from plain rules, not from the model |
| O14 | Card › ✦ Idrak | `TextEncoder`, `VectorIndex` | Small | Yes | M | Now | Compares with your examples. The other way, scoring a fixed list with a chat model, did worse in our test |
| O15 | Pad ▾ | `ChatGenerator.StreamBatchAsync` | Medium | Should fit, not measured | M | Now | Qwen3-1.7B tagged 18 of 20 right, 0.6B only 12 of 20 |

### Learning

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| L6 | Audio or image card › Study & Tour | `ISpeechRecognizer`, `ChatGenerator` | Medium | Should fit, not measured | S | Now | Mistakes in the transcript end up in the cards, so check them |
| L7 | Quiz panel | `ChatGenerator.StreamAsync`, `JsonRepairs` | Medium | Should fit, not measured | M | Now | Wrong options that are too easy are the usual weakness |
| L8 | Text card › Study & Tour | `ChatGenerator`, `ISpeechSynthesizer.SpeakStream` | Medium | Should fit, not measured | M | Now | – |
| L9 | Quiz panel | `ISpeechRecognizer`, `TuningMetrics` | Tiny | Yes | M | Now | Whisper's own mistakes would look like yours; needs whisper-small or larger |
| L10 | Chat panel | `Conversation.StreamAsync` | Huge | No | M | Now | An 8B could be tried first |

### Chat and research

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| R6 | AI workbench | `WebTools.Fetch`, `Rag.For`, `JsonRepairs` | Medium | Should fit, not measured | M | Now | Empty cells must stay empty, not guessed |
| R7 | AI workbench | `WebTools.Fetch`, `RetrievalIndex`, `Conversation` | Huge | No | L | Now | Could run on GPU and main memory together, slowly |
| R8 | Table card with options | `ChatGenerator.StreamAsync` | Medium | Should fit, not measured | S | Now | Better with a bigger model |

### Models and settings

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| M8 | Settings › AI & Models | `SpeculativeDecoding`, `GenerationOptions.Draft` | Medium | Should fit, not measured | S | Now | Not measured, and both must fit in 8 GB |
| M9 | Settings › AI & Models | `ExpertPlacements`, `WeightPlacements` | Huge | No | M | Now | Needs a lot of main memory and is slow. Not tested |
| M10 | Settings › AI & Models | `FineTuner` | Small | Should fit, not measured | L | Now | Needs a few hundred good examples; a style, not knowledge |

### Connections

| ID | Where it would be | Idrak API | Model | Your GPU | Work | Available | Keep in mind |
|---|---|---|---|---|---|---|---|
| N4 | Folder card | `CrnnRecognizer`, `ISpeechRecognizer` | Tiny | Yes | M | Now | Uses the queue of O7 |
| N5 | Settings › MCP | `MapCompletionsApi` | Medium | Should fit, not measured | M | Needs Idrak.AspNetCore | – |
| N6 | A separate app | `TranscribeFeature` | Tiny | No | L | Needs Idrak.Maui | How the cards travel to the PC is not decided |

## Helpers without an AI model

These use Idrak, but they are plain calculation, so they are not counted above.

| Helper | Where | Idrak API |
|---|---|---|
| Clean up a recording | Audio card › Tools ▾ › "Enhance ▸": Clean voice, Podcast, Lecture, Phone call, Hum removal, Repair | `AudioPipeline` |
| Clean the microphone while recording | Settings › Audio › "Clean up the microphone while recording" | `AudioPipeline` |
| Trim, split or convert a recording | Audio card: "Trim Silence", "Split by Silence into Cards", "Export as MP3... (Idrak.Audio)" | `AudioSplitters` |
| Spectrogram | Open audio card › "Spectrogram" | `AudioCodecs` |
| Flatten, clean or shrink a photo | Image card › "Photo Tools (no AI model)" (deskew, ink, palette, lighting) and "Optimize Vault Image Size (Idrak)" | `PillowImageOps`, `Foreground` |
| Repair JSON, fill a template | Code card › Tools ▾ › "Repair JSON", "Render Template" | `JsonRepairs`, `JinjaTemplate` |
| Forgiving search for Arabic and typing mistakes | Quick Open and transcripts | `TextMatchers` |

## Idrak check

Checked in the code on 24 December 2026, feature by feature. `IdrakOnlyTests` keeps the parts that code can check.

- **Downloaded:** every model comes through Idrak (`HuggingFace.DownloadFileAsync`, `HuggingFaceModels.DownloadFolderAsync`). Only the models of I1, I2 and the voice cleaner are linked by hand.
- **Controlled:** Idrak loads, unloads and places every model (`ModelHost`, `AutoWeights`, `WeightPlacements`, `DeviceListing`). Maswadda only searches for model folders and remembers which model the user chose. It counts tokens only with a model's tokenizer.

| Features | Run by | Verdict |
|---|---|---|
| W1 to W7, O1, O6, O7, R1, R2, R3, L2, L3, L4, I6 | Idrak's chat, speech and reading models | Idrak |
| S1, S2, S3, O4, O5, O9, L1, C1, C6, C7, V1 to V8 | Idrak | Idrak |
| I1, I2 | Idrak's line reader | Idrak; the model is linked by hand |
| C20 | Idrak's chat model | Idrak. Maswadda reads the names from the database, chooses the tables with plain rules when they do not fit, and checks that the query only reads |
| C2, C3, C19 | Idrak | Idrak. The rules for known errors and drafts are gone. Maswadda reads the text (languages, stack traces, line numbers) and runs the chat model the user chose |
| C4, C5 | Idrak plans and writes | Idrak. The plans made without a model and the rules that judged a failed test are gone. The safe copy and the sandbox are file handling. Maswadda runs its own steps: Idrak has `CodingAgent` for this (used by C12) |
| C12 | Idrak's coding agent and tools, with the model the user chose | Idrak. Maswadda makes the safe copy, shows the steps, refuses files for keys, and runs the tests |
| O8 | Idrak | Idrak. The list of known phrases is gone. Maswadda checks that the plan uses only listed actions and existing cards |
| W8, W9, O11, V9 | Idrak's chat model; for V9 also its speech model | Idrak. Maswadda splits nothing itself (`Chunker`) and reads the answer with `JsonRepairs`. Its own part is plain rules: date words become dates, and a name, number or date that is not in the text is dropped |
| C9, C10, C11, C14 | Idrak's chat model, or the coder model the user chose for it | Idrak. For C9 Maswadda reads the changes with git and Idrak cuts long ones (`Chunker`). Maswadda takes the code block out of the answer and refuses code that is too long |
| C21 | Idrak's chat model, or the coder model the user chose for it | Idrak. Long code is cut by `Chunker` and searched with `RetrievalIndex`, as in C8. Maswadda finds the names in the code by its own patterns, builds the page and drops what names something else |
| W17 | Idrak's chat model | Idrak. Maswadda reads the answer with `JsonRepairs`, long cards are cut by `Chunker`. Its own part is the slide view and plain rules: a card, a word or a number that is not on the cards is dropped |
| W18 | Idrak's chat model, and its speech model for a spoken request | Idrak. Maswadda reads the fields with `JsonRepairs`. Its own part is one short instruction per kind of card and plain checks that the answer fits it. An answer that does not fit is shown with the reason and is not mended by Maswadda |
| W10, L5, O10 | Idrak's chat model | Idrak. For O10 Maswadda collects the week's lists by date |
| V10 | Idrak's voices | Idrak |
| O13 | Idrak's embedding model and `VectorIndex` | Idrak. Maswadda only sets how close a pad must be to be ticked |
| R5 | Idrak holds the conversation, reads the tool calls, asks for the approval and runs them; the card index of S1 finds the cards, on all pads too; the chat's model writes, translates, summarizes and explains, with the services of W1, W3 and L5 | Idrak. Maswadda adds the list of allowed changes, the rule that the agent's model and the chat's take turns in the memory (Idrak's host loads and frees them), plain rules for dates and pad names, the checks that a card exists and is still as shown, the view with its buttons, the undo step, and the rule that ends a request when a refused change comes again or three are refused in a row |
| R9 | Idrak finds the passages, puts them into the messages, answers and reads the citations | Idrak. Maswadda adds the card, the list of cards, the saving, and keeps the search on this pad |
| S4, R4, C8 | Idrak finds the passages and answers (`Chunker`, `RetrievalIndex`, `Rag`) | Idrak. Maswadda turns a passage's place into a line number |
| I11 | Idrak's PDF reader and line reader | Idrak |
| M11 | Idrak: its plan, its load, its conversion | Idrak. Maswadda keeps the choices, checks the typed numbers and the free disk space, and writes a copy under a name of its own first. Idrak's public plan counts one format for the whole model, so below 4 bits the real size is a little larger, and the panel says so |
| M1 to M6 | Idrak | Idrak. Maswadda only searches for model folders and remembers which model the user chose |
| N1, N2 | Idrak's MCP | No model |

## Built, but out of reach

- **V8**: its model is not offered for download, only linked by hand.
- The list of MCP tools made for the local model: it is built, but never given to it. R5 does not use it on purpose.

## More ideas

Idrak can do more than this. Training models from scratch, clusters, reinforcement learning and web hosting were left out, because they do not help someone who keeps notes. For what the library offers, see [IDRAK-FEATURES-APPLICATIONS.md](IDRAK-FEATURES-APPLICATIONS.md) and [IDRAK-FEATURES-CLI.md](IDRAK-FEATURES-CLI.md).
