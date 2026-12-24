"use strict";
const main = $("main");
const s = { screen: "", ready: false, account: "", folders: [], range: false, from: "", to: "", target: "", formats: { pst: true, mbox: false, eml: false, csv: false }, error: "", busy: "", canCancel: false, accounts: [], remember: false, job: false, unfinished: null, paused: false, result: null, space: null, backTo: "home", mode: "files", sample: false, jobs: [], job_: null, wanted: "", imp: false, fileBytes: 0, to_: { via: "gmail", user: "", password: "", host: "", port: "993", separate: false }, test: "", steps: [], view: null, aboutTab: "version" };
const HISTORY = [
  ["0.6.1", "December 2026", ["A finished export has an Import button that puts its mail into another account.", "Several PST files can be imported together, so a split mailbox arrives whole.", "DupleXMail is open source under the MIT license.", "The About page says where to get support."]],
  ["0.6.0", "December 2026", ["Import also reads MBOX and EML files, one at a time or a whole folder with its subfolders."]],
  ["0.5.0", "December 2026", ["Import: load a PST file into Gmail, Yahoo, iCloud or another IMAP account. Outlook isn't needed.", "A home page with Export, Import and your prior jobs.", "Finished exports are easy to find again: open the folder or the report from the list.", "Yahoo and iCloud are set up for you when copying.", "Brighter text throughout."]],
  ["0.4.1", "December 2026", ["If your antivirus blocks a message, DupleXMail asks whether to skip it instead of stopping."]],
  ["0.4.0", "December 2026", ["Opens on a page where you choose an account, instead of going straight into the last one.", "Sign-ins are only remembered if you ask, and each one can be removed.", "Details slide out below the page, or to its right, with a live feed of every message.", "Smoother changes between screens."]],
  ["0.3.0", "December 2026", ["Downloads start while the list of messages is still being built.", "Live progress: count, speed, time left, and a clear message if things go quiet.", "More details window with every folder and a running log.", "A stopped listing carries on where it was, instead of starting over.", "Select all folders, a sidebar that fits your address, and this About screen."]],
  ["0.2.0", "December 2026", ["Copy mail straight to Gmail or another IMAP account.", "Resumes after a break, skips mail that is already there, and checks the new account afterwards."]],
  ["0.1.0", "December 2026", ["First version: save Outlook.com and Microsoft 365 mail to PST, MBOX, EML and CSV."]],
];
const CREDITS = [
  ["PstBuilder", "PST-Builder contributors", "Creates the PST files", "MIT", "https://github.com/ml6719/PST-Builder"],
  ["Bodu.Formats.Outlook.Pst", "Bodu Pty. Ltd.", "Reads PST files for Import", "MIT", "https://github.com/bslater/bodu"],
  ["MimeKit", "Jeffrey Stedfast and contributors", "Reads and writes email messages", "MIT", "https://github.com/jstedfast/MimeKit"],
  ["MailKit", "Jeffrey Stedfast and contributors", "Copies mail to IMAP accounts", "MIT", "https://github.com/jstedfast/MailKit"],
  ["Bouncy Castle", "Legion of the Bouncy Castle", "Encryption support used by MimeKit", "MIT", null],
  ["MSAL.NET", "Microsoft", "Handles Microsoft sign-in", "MIT", "https://github.com/AzureAD/microsoft-authentication-library-for-dotnet"],
  ["WebView2", "Microsoft", "Shows this window", "BSD", "https://developer.microsoft.com/microsoft-edge/webview2/"],
  ["Inter, Space Grotesk, JetBrains Mono", "Their type designers, named in the licenses", "The typefaces", "OFL", null],
];
const PRIVACY = [
  ["Your Outlook mailbox is only read", "The app asks Microsoft for permission to read mail and your basic profile, and nothing more. It has no way to change, move, send or delete anything in Outlook."],
  ["Your Microsoft password stays with Microsoft", "You sign in on Microsoft's page in your own browser. It is only remembered if you tick Remember this account, and then kept encrypted on this PC until you remove it or sign out."],
  ["No server in between", "Mail goes from Microsoft, or from your files, to this PC and then only to the files or the account you choose. FullDuplexTech never receives it."],
  ["The new account's password", "It is kept encrypted on this PC while a copy is unfinished, and deleted when the copy finishes you sign out, or you remove the job from the list. It is only sent over an encrypted connection."],
  ["Files you import are only read", "Importing never changes your PST, MBOX or EML files. PST files protected with a password are refused."],
  ["The list of prior jobs", "It stays on this PC and holds account names, file names, dates and counts, but nothing from your messages. Reports it links to list the subjects of messages that were left out. You can clear it from the home page."],
  ["Exported files are not encrypted", "PST, MBOX, EML and CSV files can be opened by anyone who can reach them. Keep them somewhere safe."],
  ["No tracking", "DupleXMail has no analytics or advertising. The Microsoft parts it uses for sign-in and for this window may send Microsoft diagnostic data of their own."],
  ["Checked for completeness", "Messages in PST, MBOX and EML exports are counted again in the finished files. Anything that could not be saved is listed for you."],
];
const LEGAL = [
  ["License", "DupleXMail is open source under the MIT license, copyright 2026 FullDuplexTech. You can use, change and share it, as long as you keep the license text with it. The full text is under Credits, Read all licenses."],
  ["Independent project", "DupleXMail is made by FullDuplexTech. It is not made, endorsed or supported by Microsoft or Google."],
  ["Trademarks", "Microsoft, Outlook and Microsoft 365 are trademarks of Microsoft. Gmail and Google are trademarks of Google. Other names belong to their owners."],
  ["No warranty", "DupleXMail is free and provided as is, without warranty of any kind. Check your exported mail before you delete anything from the original account."],
  ["Your responsibility", "Only copy mail you have the right to copy. Work and school mail may be covered by your organization's rules."],
];
const FORMATS = [["pst", "Opens in Outlook. Large mailboxes are split into parts of about 3 GB."], ["mbox", "One file per folder. Opens in Thunderbird and Apple Mail."], ["eml", "One file per message, with its attachments."], ["csv", "A list of senders, subjects and dates for Excel. No message text."]];
const btn = (id, t, f, pri, off) => el("button", { id, className: "btn" + (pri ? " pri" : ""), onclick: f, disabled: off }, t);
const head = (h, t) => el("div", { className: "stack" }, el("h1", {}, h), t && p(t));
const end = (...k) => el("div", { className: "end" }, ...k);
const link = (t, url) => el("button", { className: "text", onclick: () => send("link", { url }) }, t);
const chosen = () => s.folders.filter((f) => f.on);
const choices = () => ({ folders: chosen().map((f) => f.id), from: s.range ? s.from : null, to: s.range ? s.to : null, formats: Object.keys(s.formats).filter((f) => s.formats[f]), target: s.target });

const PROV = {
  gmail: { name: "Gmail", host: "imap.gmail.com", user: "Gmail address", pass: "App password", help: "https://support.google.com/accounts/answer/185833", why: "An app password is a 16-character code from Google, not your normal password. It needs 2-Step Verification turned on, and work or school accounts may not offer it." },
  yahoo: { name: "Yahoo", host: "imap.mail.yahoo.com", user: "Yahoo address", pass: "App password", help: "https://help.yahoo.com/kb/SLN15241.html", why: "An app password is a code you create in Yahoo's account security settings, not your normal password." },
  icloud: { name: "iCloud", host: "imap.mail.me.com", user: "iCloud Mail address", pass: "App-specific password", help: "https://support.apple.com/en-us/102654", why: "An app-specific password is a code you create in your Apple Account, not your normal password. It needs two-factor authentication turned on." },
  other: { name: "Other (IMAP)", host: "", user: "Email address", pass: "Password or app password" },
};
const via = (host) => Object.keys(PROV).find((k) => PROV[k].host === host) || "other";
const need = () => { const c = chosen(); if (!s.imp || !s.fileBytes) return c.reduce((t, f) => t + (f.sizeBytes || 0), 0); const all = s.folders.reduce((t, f) => t + f.count, 0); return all ? s.fileBytes * c.reduce((t, f) => t + f.count, 0) / all : 0; };
const jobName = (j) => { const at = j.to.split("@")[1] || "", known = { "gmail.com": "Gmail", "googlemail.com": "Gmail", "yahoo.com": "Yahoo", "icloud.com": "iCloud", "me.com": "iCloud" }[at.toLowerCase()]; return `${j.from} to ${known || j.to}`; };
const jobState = (j) => j.paused ? `Paused at ${Math.floor(j.progress * 100)}%` : `Finished ${dayOnly(j.when)}` + (j.failed ? `, ${n(j.failed)} left out` : "");
const dayOnly = (t) => { const d = new Date(t), today = new Date(), y = new Date(); y.setDate(y.getDate() - 1); return d.toDateString() === today.toDateString() ? "today" : d.toDateString() === y.toDateString() ? "yesterday" : new Intl.DateTimeFormat("en-US", { month: "long", day: "numeric", ...(d.getFullYear() !== today.getFullYear() && { year: "numeric" }) }).format(d); };
const icon = (id) => $(id).content.firstElementChild.cloneNode(true);
const goHome = () => { if (s.account || s.job) send("home"); else { s.error = ""; s.wanted = ""; show("home"); } };
const door = () => s.accounts.length ? "accounts" : "signin";
function signIn(first) {
  const go = () => { s.busy = "Finish signing in on the page that opened in your browser."; s.canCancel = true; s.error = ""; show(door()); send("signIn", { remember: s.remember, who: s.wanted }); };
  if (s.busy) return el("div", { className: "stack" }, p(s.busy), s.canCancel && el("div", { className: "btns" }, btn("cancel", "Cancel", () => send("cancelSignIn"))));
  return el("div", { className: "stack" },
    el("div", { className: "btns" }, btn("signin", first ? "Sign in with Microsoft" : "Add another account", go, first, !s.ready), btn("demo", "Try with sample mail", () => { s.error = ""; send("demo"); })),
    s.ready && el("label", { className: "opt" }, el("input", { type: "checkbox", id: "remember", checked: s.remember, onchange: (e) => { s.remember = e.target.checked; } }), first ? "Remember this account on this PC" : "Remember the account I add on this PC"),
    s.ready ? p(first ? "Works with Outlook.com, Hotmail, Live and Microsoft 365 accounts. Leave the box empty on a shared computer." : "Leave the box empty on a shared computer.") : p("Sign-in isn't set up in this copy yet: it needs a Microsoft app ID in duplexmail.json. You can still try everything with sample mail.", "note"));
}
const day = new Intl.DateTimeFormat("en-US", { dateStyle: "medium", timeStyle: "short" });

const importNext = (id) => el("section", { className: "next" }, el("div", {}, el("h2", {}, "Move this mail to a new account?"), el("p", {}, s.busy || "Import it into Gmail, Yahoo, iCloud or another account.")), el("button", { className: "dark", id: "importjob", disabled: !!s.busy, onclick: () => { s.error = ""; send("importJob", { id }); } }, "Import"));

const screens = {
  home: () => [1, [
    el("h1", { className: "sr" }, "DupleXMail"),
    s.busy && p(s.busy, "note"),
    el("div", { className: "two" },
      el("button", { className: "go2 out", id: "export", disabled: !!s.busy, onclick: () => { s.error = ""; show(door()); } }, icon("i-up"), el("span", { className: "t" }, "Export"), el("span", { className: "s" }, "Save Outlook mail to files or another account")),
      el("button", { className: "go2 in", id: "import", disabled: !!s.busy, onclick: () => { s.error = ""; show("source"); } }, icon("i-down"), el("span", { className: "t" }, "Import"), el("span", { className: "s" }, "Load PST, MBOX or EML files into Gmail or another account"))),
    el("section", { className: "stack" }, el("div", { className: "split" }, el("h2", {}, "Prior jobs"), s.jobs.some((j) => !j.paused) && el("button", { className: "text", id: "clearjobs", onclick: () => send("clearJobs") }, "Clear finished")),
      s.jobs.length ? el("ul", { className: "jobs" }, s.jobs.map((j, i) => el("li", {}, el("div", {}, el("strong", {}, jobName(j)), p(jobState(j), j.paused ? "wait" : "")),
        j.paused && el("button", { className: "text", id: "more-" + i, "aria-label": "Details of " + jobName(j), onclick: () => { s.job_ = j; show("job"); } }, "Details"),
        j.paused ? btn("go-" + i, "Continue", () => { s.error = ""; send("continueJob", { id: j.id }); }, false, !!s.busy) : btn("go-" + i, "Open", () => { s.job_ = j; show("job"); })))) : p("Nothing yet. Exports and imports you run are listed here.")),
    end(el("p", {}, "A free tool from ", link("FullDuplexTech.com", "https://fullduplextech.com")))]],

  source: () => [1, [head("What do you want to import?"), s.busy && p(s.busy, "note"),
    el("div", { className: "even" },
      el("button", { className: "card", id: "onefile", disabled: !!s.busy, onclick: () => { s.error = ""; send("pickMail"); } }, el("span", { className: "t" }, "Files"), el("span", { className: "d" }, "A PST from Outlook, an MBOX, or EML messages. You can choose several at once."), el("span", { className: "go" }, "Choose files")),
      el("button", { className: "card", id: "wholefolder", disabled: !!s.busy, onclick: () => { s.error = ""; send("pickMailFolder"); } }, el("span", { className: "t" }, "A folder"), el("span", { className: "d" }, "A folder that Export made, or any folder of MBOX or EML files. Subfolders come along as mail folders."), el("span", { className: "go" }, "Choose a folder"))),
    p("CSV files can't be imported. They only list messages and have no mail inside."),
    end(btn("back", "Back", () => { s.error = ""; show("home"); }))]],

  job: () => {
    const j = s.job_, fact = (a, b) => b && el("div", {}, el("dt", {}, a), el("dd", {}, b));
    return [1, [head(jobName(j), j.paused ? jobState(j) + ". Started " + day.format(new Date(j.when)) + "." : "Finished " + day.format(new Date(j.when)) + "."),
      el("dl", { className: "facts" }, fact(j.kind === "import" ? "Imported" : "From", j.from), fact(j.kind === "export" ? "File types" : "To", j.to), !j.paused && fact(j.kind === "export" ? "Saved" : "In the new account", `${n(j.saved)} of ${n(j.total)}`), !j.paused && fact("Left out", j.failed ? msgs(j.failed) : "None"), fact("Size", j.bytes ? size(j.bytes) : "")),
      j.folder && p("Saved in " + j.folder),
      j.gone && p("The folder this was saved in has been moved, renamed or deleted.", "note"),
      el("div", { className: "btns" }, j.paused && btn("jobgo", "Continue", () => { s.error = ""; send("continueJob", { id: j.id }); }, true), j.folder && btn("jobfolder", "Open folder", () => send("jobFolder", { id: j.id }), true), j.report && btn("jobreport", "Open report", () => send("jobReport", { id: j.id }))),
      j.canImport ? importNext(j.id) : s.busy && p(s.busy, "note"),
      end(btn("back", "Back", () => show("home")), el("div", { className: "stack" }, el("button", { className: "text", id: "forgetjob", onclick: () => send("removeJob", { id: j.id }) }, "Remove from this list"), p(j.paused ? "It can't be continued after that. Anything already saved or copied stays where it is." : "Your mail and files stay where they are.")))]];
  },

  accounts: () => [1, [head("Choose an account", "These accounts are remembered on this PC."),
    el("ul", { className: "box" }, s.accounts.map((a, i) => {
      const open = (resume) => { s.busy = "Opening " + a.name; s.canCancel = false; s.error = ""; show("accounts"); send("openAccount", { id: a.id, resume }); };
      return el("li", { className: "row wrap" },
        el("button", { className: "open", id: "open-" + i, disabled: !!s.busy, onclick: () => open(false) }, el("span", { className: "face", "aria-hidden": "true" }, a.name[0].toUpperCase()), el("span", {}, el("strong", {}, a.name), el("span", { className: "by" }, (a.lastUsed ? "Last used " + day.format(new Date(a.lastUsed)) : "Signed in earlier") + (a.unfinished ? ". " + a.unfinished : "")))),
        a.unfinished && btn("continue-" + i, "Continue it", () => open(true), true, !!s.busy),
        el("button", { className: "text", id: "forget-" + i, disabled: !!s.busy, "aria-label": "Remove " + a.name + " from this PC", onclick: () => send("forget", { id: a.id }) }, "Remove"));
    })),
    signIn(false),
    end(btn("back", "Back", goHome), p("Removing an account only deletes its saved sign-in from this PC. Your mail and exported files stay as they are."))]],

  signin: () => [1, [
    p("// free tool from FullDuplexTech.com", "mono eyebrow"), s.wanted ? head("Sign in to continue", `Sign in as ${s.wanted}. The unfinished job then carries on where it stopped.`) : head("Take your Outlook mail with you", "Save it to files on this PC, or copy it to Gmail or another email account."),
    signIn(true),
    el("div", { className: "even" }, ...[["Your password stays with Microsoft", "Their sign-in page opens in your browser. This app never sees what you type there."], ["Your mailbox is only read", "Nothing in Outlook is changed, moved or deleted."], ["No server in between", "Mail travels from Microsoft to this PC, then only to the place you choose."]].map(([a, b]) => el("div", { className: "fact" }, el("h2", {}, a), p(b)))),
    end(btn("back", "Back", goHome), p("Using a work or school account? Your organization may need to approve this app first."))]],

  choose: () => {
    const every = s.folders.length > 0 && s.folders.every((f) => f.on);
    const c = chosen(), total = c.reduce((t, f) => t + f.count, 0), bytes = need();
    const bad = s.range && (!s.from || !s.to || s.from > s.to);
    const date = (k, t) => el("label", {}, t, el("input", { type: "date", id: k, value: s[k], onchange: (e) => { s[k] = e.target.value; show("choose", k); } }));
    return [2, [head(s.imp ? "Which mail do you want to import?" : "Which mail do you want to copy?", s.imp && "From " + s.account),
      s.unfinished && el("div", { className: "note btns" }, el("span", {}, "You have an unfinished copy " + s.unfinished + "."), btn("continue", "Continue it", () => send("resume"))),
      el("div", { className: "cols" },
        el("fieldset", {}, el("legend", { className: "split" }, el("span", {}, "Folders"), el("span", { className: "num" }, `${n(c.length)} of ${n(s.folders.length)} selected`), el("button", { className: "text", id: "selectall", onclick: () => { s.folders.forEach((f) => { f.on = !every; }); show("choose", "selectall"); } }, every ? "Clear all" : "Select all folders")), el("div", { className: "box scroll" }, s.folders.map((f, i) => el("label", { className: "row", title: f.path }, el("input", { type: "checkbox", id: "folder-" + i, checked: f.on, onchange: (e) => { f.on = e.target.checked; show("choose", "folder-" + i); } }), el("span", { className: "grow" }, f.path.split("/").join(" / ")), el("span", { className: "num" }, n(f.count)))))),
        el("div", { className: "stack" }, el("fieldset", {}, el("legend", {}, "Dates"),
          el("label", { className: "opt" }, el("input", { type: "radio", name: "d", id: "all", checked: !s.range, onchange: () => { s.range = false; show("choose", "all"); } }), "All mail"),
          el("label", { className: "opt" }, el("input", { type: "radio", name: "d", id: "range", checked: s.range, onchange: () => { s.range = true; show("choose", "range"); } }), "Only between two dates"),
          s.range && el("div", { className: "stack" }, date("from", "From"), date("to", "To (included)"), bad && p("Choose two dates, with the earlier one first.", "note"))),
          el("div", {}, el("p", { className: "big", id: "total" }, msgs(total)), p((bytes ? "About " + size(bytes) + " with attachments" : s.imp ? "" : "Size not reported by Microsoft") + (s.range ? ", before the date limit" : ""))))),
      end(s.imp ? btn("back", "Back", goHome) : el("span"), btn("next", "Continue", () => show(s.imp ? "account" : "destination"), true, !total || bad))]];
  },

  destination: () => [3, [head("Where should it go?", msgs(chosen().reduce((t, f) => t + f.count, 0)) + (s.range ? ", before the date limit." : ".")),
    el("div", { className: "even" },
      el("button", { className: "card", id: "tofiles", onclick: () => show("files") }, el("span", { className: "t" }, "Save to files"), el("span", { className: "d" }, "Keep a copy on this PC or an external drive. Choose PST for Outlook, MBOX for Thunderbird and Apple Mail, or individual EML files."), el("span", { className: "go" }, "Choose file types")),
      el("button", { className: "card", id: "toaccount", onclick: () => show("account") }, el("span", { className: "t" }, "Copy to another account"), el("span", { className: "d" }, "Send it straight to Gmail or any email account that supports IMAP. Folders, dates and read status come along."), el("span", { className: "go" }, "Connect an account"))),
    end(btn("back", "Back", () => show("choose")))]],

  files: () => {
    const none = !Object.values(s.formats).some(Boolean), sp = s.space, short = sp && sp.free != null && sp.needed > sp.free;
    return [3, [head("Choose your file types"),
      el("div", { className: "box" }, FORMATS.map(([f, t]) => el("label", { className: "row" }, el("input", { type: "checkbox", id: "f-" + f, checked: s.formats[f], onchange: (e) => { s.formats[f] = e.target.checked; show("files", "f-" + f); askSpace(); } }), el("span", { className: "code" }, f.toUpperCase()), el("span", { className: "why" }, t)))),
      el("div", { className: "btns save" }, el("label", {}, "Save in", el("input", { type: "text", id: "target", value: s.target, readOnly: true, size: 60 })), btn("pick", "Change folder", () => send("pickFolder", { current: s.target }))),
      sp && sp.needed > 0 && p(`Needs up to ${size(sp.needed)} while it runs, including a working copy that is removed at the end.` + (sp.free != null ? ` This drive has ${size(sp.free)} free.` : ""), short ? "note" : ""),
      end(btn("back", "Back", () => show("destination")), btn("start", "Start saving", () => { s.error = ""; send("start", { choices: choices() }); }, true, none || short))]];
  },

  account: () => {
    const t = s.to_, pr = PROV[t.via], other = t.via === "other", gmail = t.via === "gmail", bytes = need(), days = Math.ceil(bytes / 5e8);
    const full = t.user.trim() && t.password && (!other || (t.host.trim() && +t.port > 0 && +t.port < 65536)), busy = s.test === "busy";
    const input = (k, label, type, hint) => el("label", { className: k === "port" ? "port" : "" }, label, el("input", { id: "a-" + k, type: type || "text", value: t[k], placeholder: hint || "", autocomplete: "off", spellcheck: false, oninput: (e) => { t[k] = e.target.value; s.test = ""; show("account", "a-" + k); } }));
    const tab = (k) => el("button", { className: "btn tab", id: k, "aria-pressed": String(t.via === k), onclick: () => { t.via = k; t.password = ""; s.test = ""; show("account", k); } }, PROV[k].name);
    const radio = (sep, title, id) => el("label", { className: "opt" }, el("input", { type: "radio", name: "sep", id, checked: t.separate === sep, onchange: () => { t.separate = sep; show("account", id); } }), title);
    return [3, [head("Connect the account to copy to"),
      el("div", { className: "btns" }, Object.keys(PROV).map(tab)),
      el("div", { className: "btns save" }, input("user", pr.user), input("password", pr.pass, "password")),
      other && el("div", { className: "btns save" }, input("host", "IMAP server", "text", "imap.example.com"), input("port", "Port")),
      !other ? el("div", {}, p(pr.why), link("How to get one", pr.help))
        : p("Your email provider lists these under IMAP settings. The connection is always encrypted. Outlook.com and Microsoft 365 accounts can't be used here yet."),
      el("fieldset", {}, el("legend", {}, "Where the mail goes"), radio(false, "Into matching folders (Inbox to Inbox, Sent to Sent)", "match"), radio(true, "All under one new folder called Outlook", "separate")),
      gmail && days > 1 && p(`Google lists a limit of about 500 MB of uploads a day for work accounts, and yours may have one too. At that rate, ${size(bytes)} takes around ${n(days)} days. DupleXMail waits and carries on by itself while it's open, or continues when you open it again.`, "note"),
      el("div", { className: "btns" }, btn("test", busy ? "Testing" : "Test connection", () => { s.test = "busy"; show("account", "test"); send("testTarget", target()); }, false, !full || busy),
        s.test && !busy && el("span", { role: "status", className: s.test.ok ? "good" : "bad" }, s.test.text)),
      p("The password is encrypted on this PC until the copy finishes, then deleted."),
      end(btn("back", "Back", () => { t.password = ""; s.test = ""; show(s.imp ? "choose" : "destination"); }), btn("startcopy", s.imp ? "Start importing" : "Start copying", () => { s.error = ""; send("startCopy", { choices: choices(), ...target() }); t.password = ""; s.test = ""; }, true, !full || busy))]];
  },

  saving: () => {
    const copy = s.mode === "copy";
    return [4, [head(s.paused ? "Paused" : copy ? (s.imp ? "Importing to " : "Copying to ") + s.copyUser : "Saving your mail"),
      s.error && p(s.error, "note"),
      el("div", { className: "stack" }, el("div", { className: "btns" }, el("span", { className: "big pct", id: "pct" }, "0%"), el("span", { className: "num", id: "count" })), bar("overall", "Overall progress")),
      el("p", { id: "saying" }, s.paused ? "Nothing is lost. Resume whenever you like." : "Starting."),
      el("div", { className: "btns" }, btn("pause", s.paused ? "Resume" : "Pause", () => { if (s.paused) { s.error = ""; send("resume"); } else send("pause"); }), s.paused && btn("back", "Back to choices", () => { s.job = false; drawer.hide(); show("choose"); })),
      factRow(),
      el("ul", { className: "box", id: "steplist" }, s.steps.map((k) => el("li", { className: "row step" }, el("span", { className: "grow" }, stepName(k)), bar("b-" + k, stepName(k), "thinbar"), el("span", { className: "num", id: "t-" + k }, "Waiting")))),
      p("You can pause or close the app at any time. It continues from here when you open it again" + (s.imp ? "." : " and sign in.")),
    ]];
  },

  done: () => {
    const r = s.result, f = r.failures, copy = s.mode === "copy";
    return [5, [copy ? head(msgs(r.saved) + " in your new account", `Checked in ${r.user} after copying. ${r.separate ? "Look for the folder called Outlook." : "Your folders are there too" + (r.gmail ? ", as labels." : ".")}` + (r.alreadyThere ? ` ${msgs(r.alreadyThere)} ${r.alreadyThere === 1 ? "was" : "were"} already there, so not copied twice.` : ""))
        : head(msgs(r.saved) + " saved", `Every saved message was accounted for in the finished files. ${size(r.bytes)} in ${r.folder}`),
      copy ? el("div", { className: "btns" }, r.gmail && btn("gmailopen", "Open Gmail", () => send("link", { url: "https://mail.google.com" }), true), btn("report", "Open report", () => send("openReport"))) : el("div", { className: "btns" }, btn("open", "Open folder", () => send("openFolder"), true), ...r.files.map((x) => el("span", { className: "mono num" }, x))),
      !copy && r.canImport && importNext(r.id),
      copy && r.notes.length > 0 && el("section", { className: "stack" }, el("h2", {}, "Also worth knowing"), el("ul", { className: "box scroll" }, r.notes.slice(0, 200).map((x) => el("li", { className: "row wrap" }, el("span", { className: "grow" }, x.subject || "(no subject)"), el("span", { className: "why" }, x.reason))))),
      f.length ? el("section", { className: "stack" }, el("h2", {}, msgs(f.length) + (f.length === 1 ? " needs attention" : " need attention")),
        el("ul", { className: "box scroll" }, f.slice(0, 200).map((x) => el("li", { className: "row wrap" }, el("span", { className: "grow" }, x.subject || "(no subject)"), el("span", { className: "why" }, x.reason)))),
        !s.dropped && el("div", { className: "btns" }, btn("retry", "Try these again", () => send("retry")), btn("drop", "Finish without them", () => send("dropWork"))),
        p(copy ? (s.dropped ? "Finished. The saved password has been deleted." : "The password stays saved, encrypted, so you can try again.") : s.dropped ? "The working copy has been removed. The full list is in Report.txt." : "A working copy is kept so you can try again. The full list is in Report.txt.")) : p(copy ? "Every message was copied, and the saved password has been deleted." : "Every message was saved. There's a summary in Report.txt."),
      end(el("div", {}, p(s.imp ? "Your files have not been changed." : "Your Outlook mailbox has not been changed."), link("Find more free tools at FullDuplexTech.com", "https://fullduplextech.com")), el("div", { className: "btns" }, btn("again", s.imp ? "Import more of this mail" : "Copy something else", () => show("choose")), btn("finish", "Home", goHome)))]];
  },

  about: () => {
    const tab = (k, t) => el("button", { className: "btn tab", id: "tab-" + k, "aria-pressed": String(s.aboutTab === k), onclick: () => { s.aboutTab = k; show("about", "tab-" + k); } }, t);
    const facts = (list) => el("div", { className: "box" }, list.map(([a, b]) => el("div", { className: "row wrap" }, el("strong", { className: "grow" }, a), el("span", { className: "why wide" }, b))));
    const body = {
      version: () => [el("div", { className: "btns" }, el("span", { className: "big" }, "Version " + s.version), el("span", { className: "num" }, s.built && "Built " + s.built), btn("copyversion", s.copiedVersion ? "Copied" : "Copy details for support", () => send("copyVersion"))),
        el("div", { className: "stack" }, p("Need help, or found a problem? Copy the details above and send us a ticket."), link("Get support at FullDuplexTech.com", "https://fullduplextech.com/support/?project=duplexmail")),
        ...HISTORY.map(([v, when, items]) => el("section", { className: "stack release" }, el("h2", {}, v + (v === s.version ? " (this version)" : "")), p(when), el("ul", {}, items.map((x) => el("li", {}, x)))))],
      credits: () => [p("These open-source projects do the hard parts, and we're grateful to the people who made them."),
        el("ul", { className: "box" }, CREDITS.map(([a, by, what, lic, u]) => el("li", { className: "row wrap" }, el("span", { className: "grow" }, u ? link(a, u) : a, el("span", { className: "by" }, by)), el("span", { className: "why" }, what), el("span", { className: "num" }, lic)))),
        el("div", { className: "btns" }, btn("licenses", "Read all licenses", () => show("licenses")))],
      privacy: () => [p("What DupleXMail does with your mail and your accounts. These are our own statements. No outside company has audited or certified the app."), facts(PRIVACY)],
      legal: () => [facts(LEGAL), el("div", { className: "btns" }, btn("visit", "Visit FullDuplexTech.com", () => send("link", { url: "https://fullduplextech.com" })))],
    }[s.aboutTab]();
    return [0, [head("About DupleXMail", "A free tool from FullDuplexTech."), el("div", { className: "btns" }, tab("version", "Version history"), tab("credits", "Credits"), tab("privacy", "Privacy and security"), tab("legal", "Legal")), ...body, end(btn("back", s.backTo === "saving" ? "Back to progress" : "Back", () => show(s.backTo)))]];
  },

  licenses: () => { const pre = el("pre", { className: "box license mono", tabIndex: 0 }, "Loading"); fetch("licenses.txt").then((r) => r.text()).then((t) => { pre.textContent = t; }); return [0, [head("Licenses"), pre, end(btn("back", "Back", () => show("about")))]]; },
};

const ORDER = ["home", "job", "source", "signin", "accounts", "choose", "destination", "files", "account", "saving", "done", "about", "licenses"];
const STEPS = { out: ["Sign in", "Choose mail", "Destination", "Copy"], in: ["Choose file", "Choose mail", "New account", "Import"] };
const steps = STEPS.out.map((t, i) => { const mark = el("span", { className: "n" }, String(i + 1)), name = el("span", {}, t); return { mark, name, li: el("li", {}, mark, name) }; });
$("steps").replaceChildren(...steps.map((x) => x.li));

// The old page fades out over the new one as it slides in. The copy can't be clicked, so nothing has to wait for it.
function leave() {
  if (!main.childElementCount || calm()) return;
  const old = main.cloneNode(true), box = main.getBoundingClientRect(), top = $("scroller").getBoundingClientRect().top;
  old.removeAttribute("id"); old.querySelectorAll("[id]").forEach((e) => e.removeAttribute("id")); old.querySelectorAll("[name]").forEach((e) => e.removeAttribute("name"));
  old.className = "ghost"; old.inert = true; old.setAttribute("aria-hidden", "true");
  Object.assign(old.style, { left: box.left + "px", top: box.top - top + "px", width: box.width + "px", height: box.height + "px" });
  $("frame").append(old); play(old, [{ opacity: 1 }, { opacity: 0 }], 140).then(() => old.remove());
}

function show(name, focus) {
  const caret = focus && document.activeElement?.id === focus ? document.activeElement.selectionStart : null;
  const moved = s.screen !== name, scroll = main.querySelector(".scroll")?.scrollTop || 0;
  const forward = ORDER.indexOf(name) >= ORDER.indexOf(s.screen);
  if (moved && s.screen) leave();
  s.screen = name; document.body.dataset.screen = name;
  const at_ = name === "about" || name === "licenses" ? s.backTo : name;   // these pages have no steps to show
  document.body.toggleAttribute("data-plain", ["home", "job", "source"].includes(at_));
  const [at, kids] = screens[name]();
  if (at) s.step = at;
  const step = at || s.step || 1;   // About keeps showing where the person was
  main.replaceChildren(...[s.error && name !== "saving" && p(s.error, "note"), ...kids].filter(Boolean));
  if (name === "saving") tick();
  steps.forEach(({ li, mark, name: label }, i) => { label.textContent = STEPS[s.imp ? "in" : "out"][i]; li.className = i + 1 < step ? "was" : i + 1 === step ? "now" : ""; if (i + 1 === step) li.setAttribute("aria-current", "step"); else li.removeAttribute("aria-current"); mark.textContent = i + 1 < step ? "✓" : String(i + 1); });
  $("account").hidden = !s.account; $("who").textContent = s.account; $("who").title = s.account;
  $("wholabel").textContent = s.imp ? "Importing from" : "Signed in as"; $("gohome").hidden = s.job && !s.paused;
  $("leave").hidden = s.imp || (s.job && !s.paused);   // pause first, so a click can't cut a job short
  if (focus) { const f = $(focus); f?.focus(); if (f?.type === "text" || f?.type === "password") f.setSelectionRange(caret ?? f.value.length, caret ?? f.value.length); const b = main.querySelector(".scroll"); if (b) b.scrollTop = scroll; }
  else if (moved) { main.focus({ preventScroll: true }); $("scroller").scrollTop = 0; }
  if (moved) play(main, [{ opacity: 0, transform: `translateX(${forward ? 18 : -18}px)` }, { opacity: 1, transform: "none" }], 240);
  if (moved && name === "files") askSpace();
}
const target = () => { const t = s.to_; return { copy: { host: PROV[t.via].host || t.host.trim(), port: PROV[t.via].host ? 993 : +t.port, user: t.user.trim(), separate: t.separate }, password: t.password }; };
// The progress screen changes text in place. Rebuilding it would lose clicks and keyboard focus.
function tick() {
  const v = s.view; if (!v || !$("pct")) return;
  const pct = Math.floor(v.overall * 100);
  put("pct", pct + "%"); fill("overall", v.overall);
  put("count", (v.stage === "list" ? n(v.done) + " messages found so far" : v.total ? `${stepName(v.stage)}: ${n(v.done)} of ${n(v.total)}` : ""));
  if (!s.paused) put("saying", saying(v));
  $("saying").classList.toggle("bad", !s.paused && (v.waitingFor > 0 || (online(v) && v.quietFor >= 30)));
  putFacts(v, s.paused);
  for (const x of v.steps) {
    fill("b-" + x.key, x.state === "done" ? 1 : x.total ? x.done / x.total : 0);
    put("t-" + x.key, x.state === "done" ? "Done" : x.state === "waiting" ? "Waiting" : s.paused ? "Paused" : x.detail === "Checking" ? "Checking" : `${n(x.done)} of ${n(x.total)}`);
  }
}
// Moves on, but never pulls the person away from About while they are reading it.
const go = (name) => { if (s.screen === "about" || s.screen === "licenses") { s.backTo = name; show(s.screen); } else show(name); };
const askSpace = () => send("space", { choices: choices() });

function onHost(m) {
  switch (m.type) {
    case "init": Object.assign(s, { ready: m.ready, target: m.target, version: m.version, built: m.built }); return;
    case "busy": s.busy = m.message; s.canCancel = !!m.cancel; return show(["home", "source", "job", "done"].includes(s.screen) ? s.screen : door());
    case "landing": s.job = false; drawer.hide(); fromFile = false; Object.assign(s, { accounts: m.accounts, jobs: m.jobs, imp: false, wanted: "", account: "", folders: [], result: null, view: null, paused: false, unfinished: null, error: "", busy: "", remember: false }); s.to_.password = ""; return show(m.to === "accounts" ? door() : "home");
    case "signInFor": s.busy = ""; s.wanted = m.name; return show("signin");
    case "folders": fromFile = m.import; Object.assign(s, { imp: m.import, fileBytes: m.fileBytes || 0, wanted: "", account: m.account, folders: m.folders, unfinished: m.unfinished, sample: m.sample, busy: "", error: "" }); s.to_.separate = m.sample; s.to_.password = ""; s.test = ""; return show("choose");
    case "target": s.target = m.path; return show("files", "pick"), askSpace();
    case "space": s.space = m; if (s.screen === "files") show("files", document.activeElement?.id); return;
    case "started": if (!s.job) drawer.reset(); drawer.show(); Object.assign(s, { job: true, mode: m.copy ? "copy" : "files", copyUser: m.copy || "", steps: m.copy ? ["list", "copy", "verify"] : ["list", "download", ...m.formats.map((x) => x.toLowerCase())], view: null, paused: false, error: "", unfinished: null, dropped: false }); return go("saving");
    case "activity": s.view = m.view; drawer.update(m.view, m.feed); if (s.screen === "saving") tick(); return;
    case "blocked": put("b-subject", m.subject || "(no subject)"); put("b-from", m.from || "Unknown"); put("b-when", day.format(new Date(m.receivedUtc))); put("b-folder", m.folder.split("/").join(" / ")); if (!$("blocked").open) { $("blocked").showModal(); $("b-skip").focus(); play($("blocked"), [{ opacity: 0, transform: "translateY(12px)" }, { opacity: 1, transform: "none" }], 220); } return;
    case "paused": $("blocked").close(); if (!s.account) return; s.paused = true; s.error = m.message || ""; return go("saving");
    case "done": case "copied": if (!s.account) return; s.result = m; s.job = false; drawer.hide(); return go("done");
    case "docked": return drawer.docked(m.to);
    case "logCopied": return drawer.copied();
    case "versionCopied": s.copiedVersion = true; if (s.screen === "about") show("about", "copyversion"); return;
    case "targetOk": { const want = need(), low = m.free != null && m.free < want; s.test = { ok: !low, text: low ? `Connected, but only ${size(m.free)} is free there and this mail needs ${size(want)}.` : "Connected. " + (m.free != null ? size(m.free) + " free." : "Ready to copy.") }; if (s.screen === "account") show("account", "startcopy"); return; }
    case "targetBad": s.test = { ok: false, text: m.message }; if (s.screen === "account") show("account", "test"); return;
    case "needPassword": { const c = m.choices; s.folders.forEach((f) => { f.on = c.folders.includes(f.id); }); Object.assign(s, { range: !!(c.from || c.to), from: c.from || "", to: c.to || "" }); } Object.assign(s.to_, { via: via(m.copy.host), host: m.copy.host, port: String(m.copy.port), user: m.copy.user, separate: m.copy.separate, password: "" }); s.error = "Enter the password again to carry on."; return show("account", "a-password");
    case "workDropped": s.dropped = true; return show("done");
    case "error": s.busy = ""; s.error = m.message; return show(s.screen || "home");
  }
}
window.chrome.webview.addEventListener("message", (e) => onHost(e.data));
$("gohome").onclick = $("tophome").onclick = goHome;
$("topaccounts").onclick = () => { s.error = ""; show(door()); };
$("about").onclick = $("topabout").onclick = () => { if (s.screen !== "about" && s.screen !== "licenses") s.backTo = s.screen; s.copiedVersion = false; show("about"); };
for (const [id, answer] of [["b-skip", () => send("blocked", { all: false })], ["b-all", () => send("blocked", { all: true })], ["b-pause", () => send("pause")]]) $(id).onclick = () => { $("blocked").close(); answer(); };
$("blocked").oncancel = (e) => e.preventDefault();   // Escape shouldn't decide this
$("signout").onclick = () => send("signOut");
$("switch").onclick = () => send("switchAccount");
document.querySelectorAll("[data-link]").forEach((b) => { b.onclick = () => send("link", { url: b.dataset.link }); });
send("init");
