# DupleXMail

A free Windows tool from [FullDuplexTech](https://fullduplextech.com) for moving mail. It saves Outlook.com and Microsoft 365 mail to PST, MBOX, EML and CSV, copies it to another account, and imports PST, MBOX and EML files into Gmail, Yahoo, iCloud or another IMAP account. Outlook does not need to be installed.

![The home page, with Export, Import and prior jobs](docs/screenshots/01-home.png)

| | |
|---|---|
| ![Choosing folders and dates](docs/screenshots/04-choose-mail.png) | ![Progress with the live activity drawer](docs/screenshots/09-details-right.png) |
| ![A finished export, with an Import button](docs/screenshots/11-export-finished.png) | ![Choosing files or a folder to import](docs/screenshots/13-import-source.png) |

More pictures are in [docs/screenshots](docs/screenshots). They show made-up sample mail.

## Requirements

Windows 10 or 11 (64-bit) with the Microsoft Edge WebView2 Runtime, which most PCs already have. Keep `duplexmail.json` next to `DupleXMail.exe`: it holds the app ID used for Microsoft sign-in.

- Sign-in happens on Microsoft's page. The app never sees a password.
- It asks for read-only access and only sends read requests.
- Mail goes from Microsoft to this PC, then only to the place you choose. No server in between.
- Exports can be paused, and continue after a restart.
- PST, MBOX and EML are counted after they are written. Anything missing is listed in `Report.txt`.

## Microsoft sign-in

`duplexmail.json` holds the client ID of FullDuplexTech's own registration with Microsoft. It is public, not a secret. If you make your own version of the app, register it yourself and use your own ID: see [docs/microsoft-registration.md](docs/microsoft-registration.md). **Try with sample mail** works without signing in.

## Home page

- **Export** saves Outlook.com or Microsoft 365 mail to files, or copies it to another account.
- **Import** loads PST, MBOX or EML files into Gmail, Yahoo, iCloud or another IMAP account. Choose files, a folder that Export made, or any folder of MBOX or EML files. A mailbox split into several PST files can be imported in one go, and a finished export has its own **Import** button. Outlook isn't needed, and your files are only ever read.
- **Prior jobs** lists what you've run. Continue a paused job, or open a finished one to get to its folder and report. The list stays on this PC.

CSV can't be imported, because it has no mail inside. EML files don't record whether a message was read, so they arrive as read.

Import leaves out contacts, calendar entries and tasks, because a mail account has nowhere to put them. It refuses PST files protected with a password, and it can't read OST files. Outlook.com and Microsoft 365 can't be import targets yet.

## Accounts

**Export** opens a page where you choose an account. A sign-in is only remembered if you tick **Remember this account**, and is then encrypted for the current Windows user until you remove it or sign out. Each account can have one unfinished job, which **Continue it** picks up.

## While it runs

- Downloads start while the list of messages is still being built. The progress screen shows counts, speed and time left, and says so if nothing arrives for 30 seconds.
- **More details** opens a drawer below the page, or to its right, with a live feed and every folder. **Copy log** leaves out the subjects of messages that copied fine; it includes folder names and the subjects of messages that failed.
- If antivirus blocks a message, you're asked whether to skip it. Skipped messages are listed at the end and stay in Outlook. DupleXMail never works around the antivirus.
- Pause or close at any time. Listing and downloading both carry on where they stopped.

## Copying to another account

- **Gmail** needs an [app password](https://support.google.com/accounts/answer/185833), which needs 2-Step Verification. Google lists a limit of about 500 MB of IMAP uploads a day for Workspace accounts, and other accounts may have one too. DupleXMail waits and tries again every hour.
- **Yahoo** and **iCloud** are set up for you, and also need an app password.
- **Other providers** need their IMAP server name. The connection is always encrypted and the certificate is always checked.
- Mail goes into matching folders, or all under one new folder called Outlook. Subfolders of built-in folders, such as Inbox/Projects, go under Outlook either way.
- Messages already in the new account are not copied twice. Afterwards the new account is checked, and anything missing is listed.
- The password is encrypted for the current Windows user, and deleted when the copy finishes or you sign out.

## Build

Needs the .NET 10 SDK.

    dotnet test tests/DupleXMail.Tests
    dotnet publish src/DupleXMail -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o dist

How the code fits together is described in [docs/architecture.md](docs/architecture.md).

The window test runs export, copy and import in the real app against a local test server. It needs a Debug build, with `DXM_WINDOW` set to the app's path and `DXM_SHOTS` to a folder for pictures.

`DupleXMail.exe --shots <folder>` walks the sample mailbox through every screen and saves pictures.

## Known limits

- A full export of a real Microsoft 365 mailbox (24,446 messages, 3.1 GB PST) has been completed, and a small folder has been imported into a real account.
- Not yet tried with real data: PST files made by Outlook itself, MBOX files from Thunderbird, Apple Mail or Google Takeout, a full-size import, and exports large enough to be split into several PSTs. These are covered only by tests with made-up mail.
- The app isn't code-signed, so Windows may show a warning the first time it is opened.
- Work and school accounts may need their administrator to approve the app.
- Calendar, contacts, shared mailboxes and online archives are not exported.
- Mail can't be copied to another Outlook.com or Microsoft 365 account, which don't accept passwords over IMAP.
- A message with no Message-ID could be copied twice if the connection drops while it is being sent.

## More

- [Changelog](CHANGELOG.md)
- [Privacy and security](PRIVACY.md)
- [Third-party notices](THIRD-PARTY-NOTICES.md): PstBuilder, Bodu, MimeKit, MailKit, Bouncy Castle, MSAL.NET, WebView2, Inter, Space Grotesk and JetBrains Mono

## Support

Send a bug report, idea or question from the [FullDuplexTech support page](https://fullduplextech.com/support/?project=duplexmail). In the app, **About > Copy details for support** copies the version details to include.

## License

[MIT](LICENSE), copyright 2026 FullDuplexTech. The projects it is built on keep their own licenses.

DupleXMail is not made, endorsed or supported by Microsoft or Google. It is provided as is, without warranty. Check your exported mail before you delete anything from the original account.
