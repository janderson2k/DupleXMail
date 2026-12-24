# How DupleXMail fits together

A .NET 10 WinForms window hosts a WebView2 page. The page draws the screens; C# does the work. They exchange JSON messages.

## Projects

| Folder | What it is |
|---|---|
| `src/DupleXMail.Core` | The engine: reading, writing, copying. No user interface. |
| `src/DupleXMail` | The Windows app: window, Microsoft sign-in, saved settings, and the screens in `web/`. |
| `tests/DupleXMail.Tests` | Tests, with a pretend Microsoft Graph and a pretend IMAP server. |

## Engine

| File | Job |
|---|---|
| `Models.cs` | Shared types. `IMailSource` is anything mail can be read from. |
| `GraphMailSource.cs` | Reads a Microsoft mailbox. Only sends GET requests, at most 4 at once, and waits when asked to slow down. |
| `ImportSource.cs` | Opens files for import; reads MBOX and EML. |
| `PstMailSource.cs`, `MapiToMime.cs`, `RtfBody.cs` | Read a PST and rebuild ordinary emails from it. |
| `CombinedSource.cs` | Joins several files into one mailbox, such as split PST parts. |
| `SampleMailSource.cs` | Made-up mail for trying the app without signing in. |
| `ExportEngine.cs` | Lists and downloads mail, writes the files, then counts what was written. |
| `PstWriter.cs`, `PstChecker.cs`, `TextWriters.cs` | Write and check PST, MBOX and CSV. |
| `CopyEngine.cs`, `ImapTarget.cs` | Copy into an IMAP account, then check the account. Used by both Copy and Import. |
| `MailIndex.cs` | The numbered message list on disk that lets a stopped job continue. |
| `Activity.cs` | Progress figures and the live feed. |
| `JobStore.cs` | Unfinished jobs and the list of prior jobs. |

## App

| File | Job |
|---|---|
| `MainForm.cs` | Handles every message from the page and runs jobs. |
| `Auth.cs` | Microsoft sign-in and encrypted storage of sign-ins and passwords. |
| `WebHost.cs` | Serves the page from inside the app under a strict content security policy. |
| `ScreenshotTour.cs` | `--shots <folder>`: walks every screen and saves pictures. |
| `web/app.js`, `drawer.js`, `shared.js`, `app.css` | The screens. |

## Rules worth keeping

- The Microsoft mailbox and imported files are only ever read.
- Every message is either copied or listed as left out. Finished files and accounts are counted again.
- Text from mail is added to the page as text, never as HTML.
- Connections to mail accounts are always encrypted, and certificates always checked.
- Blocked messages are skipped, never worked around.

## What it stores

In `%LOCALAPPDATA%\DupleXMail`: remembered sign-ins and passwords for unfinished copies (encrypted for the current Windows user), unfinished jobs, the prior jobs list and copy reports. An unfinished export also keeps a `.duplexmail` folder inside its own export folder.
