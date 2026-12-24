using System.Text;
using MimeKit;
using PstBuilder.Eml;
using PstBuilder.Ltp;
using PstBuilder.Messaging;

namespace DupleXMail.Core;

/// <summary>Turns a raw email into a PST message, correcting what PstBuilder.Eml 1.3 leaves out or gets wrong.</summary>
public static class PstWriter
{
    public const long PartSize = 3L * 1024 * 1024 * 1024;

    public static MessageItem Convert(byte[] eml, MessageInfo info)
    {
        var mime = MimeMessage.Load(new MemoryStream(eml));
        var item = EmlMapper.ToMessageItem(eml, info.ReceivedUtc, info.SentUtc, (info.IsRead ? 1 : 0) | (info.IsDraft ? 8 : 0));

        SetText(item, 0x007D, RawHeaders(eml));                       // full internet headers
        if ((info.MessageId ?? (mime.MessageId is { } id ? $"<{id}>" : null)) is { } mid) SetText(item, 0x1035, mid);
        item.Properties.RemoveAll(p => p.PropId == 0x3FDE);
        item.Properties.Add(Property.Int32(0x3FDE, 65001));           // HTML is stored as UTF-8, so say so
        if (!item.Recipients.Any(r => r.RecipientType == 3))
            foreach (var b in mime.Bcc.Mailboxes)
                item.Recipients.Add(new RecipientItem { DisplayName = string.IsNullOrEmpty(b.Name) ? b.Address : b.Name, EmailAddress = b.Address, AddressType = "SMTP", RecipientType = 3 });

        // PstBuilder drops attached emails and extra text parts, so list every non-body part here instead.
        item.Attachments.Clear();
        item.Attachments.AddRange(Attachments(mime));
        return item;
    }

    static void SetText(MessageItem item, ushort prop, string value)
    {
        item.Properties.RemoveAll(p => p.PropId == prop);
        item.Properties.Add(Property.Unicode(prop, value));
    }

    static string RawHeaders(byte[] eml)
    {
        int end = eml.AsSpan().IndexOf("\r\n\r\n"u8);
        if (end < 0) end = eml.AsSpan().IndexOf("\n\n"u8);
        return Encoding.UTF8.GetString(eml, 0, end < 0 ? Math.Min(eml.Length, 32768) : end) + "\r\n";
    }

    public static List<AttachmentItem> Attachments(MimeMessage mime)
    {
        var list = new List<AttachmentItem>();
        string? html = mime.HtmlBody, text = mime.TextBody;
        bool textDone = false, htmlDone = false;
        int n = 0;
        foreach (var part in mime.BodyParts)
        {
            n++;
            if (part is TextPart { IsAttachment: false } t)
            {
                if (!htmlDone && html != null && t.IsHtml && t.Text == html) { htmlDone = true; continue; }
                if (!textDone && text != null && t.IsPlain && t.Text == text) { textDone = true; continue; }
            }
            if (part is MessagePart { Message: { } inner })
            {
                using var ms = new MemoryStream(); inner.WriteTo(ms);
                list.Add(new AttachmentItem { FileName = SafeNames.Clean(inner.Subject, "Attached message", 120) + ".eml", Content = ms.ToArray(), MimeType = "message/rfc822" });
            }
            else if (part is MimePart p)
            {
                using var ms = new MemoryStream(); p.Content?.DecodeTo(ms);
                var name = p.FileName ?? (p.ContentType.IsMimeType("text", "calendar") ? "invite.ics"
                    : $"part-{n}" + (MimeTypes.TryGetExtension(p.ContentType.MimeType, out var ext) ? ext : ".bin"));
                bool inline = p.ContentId is { Length: > 0 } cid && html?.Contains("cid:" + cid, StringComparison.OrdinalIgnoreCase) == true;
                list.Add(new AttachmentItem { FileName = name, Content = ms.ToArray(), MimeType = p.ContentType.MimeType, ContentId = p.ContentId, IsInline = inline });
            }
        }
        return list;
    }
}
