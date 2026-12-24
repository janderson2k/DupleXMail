# Register DupleXMail with Microsoft

You do this once. Everyone who uses DupleXMail then shares the same registration.

**Before you start:** use an account that isn't your work account. Microsoft asks for an Azure account with a directory (tenant). If your account has none, sign up for Azure first. The registration itself is free.

1. Go to https://entra.microsoft.com and sign in.
2. Open **Entra ID > App registrations > New registration**.
3. Name: `DupleXMail`. People see this name when they sign in.
4. Supported account types: **Any Entra ID Tenant + Personal Microsoft accounts**.
5. Redirect URI: choose the **Public client / native (mobile & desktop)** platform and enter `http://localhost`. If the form doesn't offer it, add it after registering, under **Authentication > Add Redirect URI > Mobile and desktop applications**.
6. Select **Register**.
7. Under **API permissions**, choose **Add a permission > Microsoft Graph > Delegated permissions**, then add `Mail.Read` and `User.Read`. Add nothing else. DupleXMail never needs to write.
8. On **Overview**, copy the **Application (client) ID**.
9. Paste it into `duplexmail.json`, next to `DupleXMail.exe`:

   ```json
   { "clientId": "00000000-0000-0000-0000-000000000000" }
   ```

Then close and reopen DupleXMail, which reads this file when it starts.

The client ID is not a secret. Don't create a client secret: a desktop app can't keep one, and DupleXMail doesn't use one.

Microsoft renames these menus from time to time, so a label may differ slightly.

## Before giving the app to other people

- Work and school accounts may see "unverified" or need an administrator's approval. Publisher verification reduces this. It needs a registration made with a work or school (Entra) account and a Microsoft partner account; one made with a personal Microsoft account can't be verified.
- In the registration's **Branding & properties**, add your home page and a privacy statement address.
