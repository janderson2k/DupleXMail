using System.Security.Cryptography;
using System.Text;
using Bodu.Formats.Outlook;
using MimeKit;

namespace DupleXMail.Core;

/// <summary>Turns a message stored the Outlook way back into an ordinary email.</summary>
static class MapiToMime
{
    public static MessageInfo Describe(OutlookMailMessage m, string id, string folder)
    {
        int flags = m.Properties.GetInt32(MapiPropertyIds.MessageFlags) ?? 1;
        var sent = Sent(m); var got = m.ReceivedTime?.UtcDateTime ?? sent;
        return new(id, folder, Subject(m), m.SenderName ?? m.SenderEmailAddress ?? "", m.Properties.GetString(MapiPropertyIds.DisplayTo) ?? "", got, sent, (flags & 1) != 0, (flags & 8) != 0, MessageId(m), m.Properties.GetBoolean(MapiPropertyIds.HasAttachments) ?? false);
    }

    static DateTime Sent(OutlookMailMessage m) => (m.SentTime ?? m.ReceivedTime ?? m.Properties.GetDateTime(MapiPropertyIds.CreationTime) ?? DateTimeOffset.UnixEpoch).UtcDateTime;
    // Outlook marks where "RE: " ends with two hidden characters at the start.
    static string Subject(OutlookMailMessage m) => m.Subject is not { } s ? "" : s.Length >= 2 && s[0] == '\x01' ? s[2..] : s;

    /// <summary>The message's own ID, or one worked out from its contents so that running an import twice doesn't double it.</summary>
    static string MessageId(OutlookMailMessage m)
    {
        if (ImapTarget.Normal(m.InternetMessageId) is { } own && !own.Any(c => c <= ' ' || c > '~')) return $"<{own}>";
        var text = string.Join('\n', Subject(m), m.SentTime?.UtcTicks, m.ReceivedTime?.UtcTicks, m.SenderEmailAddress, m.SenderName, m.Properties.GetString(MapiPropertyIds.DisplayTo), m.Properties.GetString(MapiPropertyIds.DisplayCc),
            m.Properties.GetBinary(0x300B) is { } key ? System.Convert.ToHexString(key.Span) : m.Properties.GetInt32(MapiPropertyIds.MessageSize)?.ToString());
        return $"<{System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant()}@import.duplexmail>";
    }

    /// <summary>"lost" is told about any attachment that can't be carried over.</summary>
    public static MimeMessage Convert(OutlookMailMessage m, Action<ExportFailure> lost, int depth = 0)
    {
        var mime = new MimeMessage(); mime.Headers.Clear();
        if (m.TransportMessageHeaders is { Length: > 0 } raw)
            try
            {
                foreach (var h in HeaderList.Load(new MemoryStream(Encoding.UTF8.GetBytes(raw.Trim() + "\r\n\r\n"))))
                    if (!h.Field.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) && h.Id != HeaderId.MimeVersion) mime.Headers.Add(h);
            }
            catch (FormatException) { mime.Headers.Clear(); }   // not real headers, so build them below

        if (mime.From.Count == 0) mime.From.Add(Address(m.Properties, "", 0x5D02, 0x0065, 0x0064, 0x0042) ?? Address(m.Properties, "", 0x5D01, 0x0C1F, 0x0C1E, 0x0C1A) ?? new MailboxAddress("Unknown sender", "unknown@import.invalid"));
        bool noTo = mime.To.Count == 0, noCc = mime.Cc.Count == 0, noBcc = mime.Bcc.Count == 0;
        foreach (var r in m.Recipients)
        {
            var (list, empty) = ((int)(r.RecipientType ?? (OutlookRecipientType)1) & 0xF) switch { 2 => (mime.Cc, noCc), 3 => (mime.Bcc, noBcc), _ => (mime.To, noTo) };
            if (empty && Address(r.Properties, r.DisplayName ?? "", 0x39FE, 0x3003, 0x3002, 0x3001) is { } a) list.Add(a);
        }
        if (!mime.Headers.Contains(HeaderId.Subject)) mime.Subject = Subject(m);
        if (!mime.Headers.Contains(HeaderId.Date)) mime.Date = new DateTimeOffset(Sent(m), TimeSpan.Zero);
        mime.Headers.Replace(HeaderId.MessageId, MessageId(m));
        mime.Body = Secure(m) ?? Body(m, lost, depth);
        return mime;
    }

    static MailboxAddress? Address(MapiPropertyCollection p, string name, ushort smtp, ushort address, ushort type, ushort display)
    {
        name = p.GetString(display) ?? name;
        var a = p.GetString(smtp);
        if (string.IsNullOrWhiteSpace(a)) a = p.GetString(address);
        if (string.IsNullOrWhiteSpace(a)) return name.Length == 0 ? null : new(name, "unknown@import.invalid");
        // Mail sent inside a company may only have its internal Exchange address, which means nothing elsewhere.
        if (string.Equals(p.GetString(type), "EX", StringComparison.OrdinalIgnoreCase) && !a.Contains('@'))
        {
            var last = new string([.. a[(a.LastIndexOf('=') + 1)..].Where(char.IsAsciiLetterOrDigit)]);
            return new(name.Length > 0 ? name : last, (last.Length > 0 ? last : "unknown").ToLowerInvariant() + "@exchange.invalid");
        }
        return new(name, a.Trim());
    }

    /// <summary>Signed and encrypted mail is stored whole in one attachment, and must go across untouched to stay valid.</summary>
    static MimeEntity? Secure(OutlookMailMessage m)
    {
        if (m.MessageClass?.StartsWith("IPM.Note.SMIME", StringComparison.OrdinalIgnoreCase) != true || m.Attachments.Count != 1) return null;
        using var ms = new MemoryStream(); using (var s = m.Attachments[0].OpenContentStream()) s.CopyTo(ms);
        ms.Position = 0;
        if (m.MessageClass.EndsWith("MultipartSigned", StringComparison.OrdinalIgnoreCase))
            try { if (MimeEntity.Load(ms) is Multipart whole) return whole; } catch (FormatException) { }
        else return new MimePart("application", "pkcs7-mime") { FileName = "smime.p7m", ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(ms.ToArray())) };
        return null;
    }

    static MimeEntity Body(OutlookMailMessage m, Action<ExportFailure> lost, int depth)
    {
        string? html = m.BodyHtml, text = m.BodyText, rtf = m.BodyRtf;
        byte[]? keepRtf = null;
        if (string.IsNullOrEmpty(html) && !string.IsNullOrEmpty(rtf))
        {
            (html, var plain) = RtfBody.Unwrap(rtf);
            if (string.IsNullOrEmpty(text)) text = plain;
            if (html == null && plain == null) keepRtf = Encoding.Latin1.GetBytes(rtf);   // real rich text: keep its look as an attachment
        }
        var b = new BodyBuilder { HtmlBody = string.IsNullOrEmpty(html) ? null : html, TextBody = string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(html) ? null : text ?? "" };
        if (keepRtf != null) b.Attachments.Add("Formatted message.rtf", keepRtf, new ContentType("application", "rtf"));

        int n = 0;
        foreach (var a in m.Attachments)
        {
            n++;
            var name = string.IsNullOrWhiteSpace(a.FileName) ? $"attachment-{n}" : a.FileName;
            try
            {
                if (a.Method == OutlookAttachmentMethod.EmbeddedMessage)
                {
                    if (depth >= 10) throw new FormatException();
                    b.Attachments.Add(new MessagePart { Message = Convert(a.OpenMessage(), lost, depth + 1) }); continue;
                }
                using var ms = new MemoryStream(); using (var s = a.OpenContentStream()) s.CopyTo(ms);
                var bytes = ms.ToArray();
                if ("message/rfc822".Equals(a.MimeTag, StringComparison.OrdinalIgnoreCase))
                    try { b.Attachments.Add(new MessagePart { Message = MimeMessage.Load(new MemoryStream(bytes)) }); continue; } catch (FormatException) { }
                var cid = a.ContentId?.Trim('<', '>', ' ');
                bool inline = !string.IsNullOrEmpty(cid) && html?.Contains("cid:" + cid, StringComparison.OrdinalIgnoreCase) == true;
                if (!ContentType.TryParse(a.MimeTag ?? "", out var type) || type.MediaType is "message" or "multipart") type = ContentType.Parse(MimeTypes.GetMimeType(name));
                var part = new MimePart(type) { FileName = name, ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(bytes)), ContentDisposition = new ContentDisposition(inline ? "inline" : "attachment") { FileName = name } };
                if (!string.IsNullOrEmpty(cid)) part.ContentId = cid;
                (inline ? b.LinkedResources : b.Attachments).Add(part);
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException or NotSupportedException or InvalidDataException or EndOfStreamException or ArgumentException)
            {
                lost(new(Subject(m), "", $"Copied without its attachment \"{name}\", which could not be read from the PST file"));
            }
        }
        return b.ToMessageBody();
    }
}
