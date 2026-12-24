namespace DupleXMail.Core;

/// <summary>A mail folder. Path uses "/" between levels and is already safe for files and PSTs.</summary>
public record MailFolder(string Id, string Name, string Path, int Count, long? SizeBytes, bool OffByDefault, FolderKind Kind = FolderKind.Normal);

public enum FolderKind { Normal, Inbox, Sent, Drafts, Archive, Deleted, Junk }

public record MessageInfo(string Id, string FolderPath, string Subject, string From, string To,
    DateTime ReceivedUtc, DateTime SentUtc, bool IsRead, bool IsDraft, string? MessageId, bool HasAttachments);

public record ExportRequest(string Account, IReadOnlyList<MailFolder> Folders, DateTime? FromUtc, DateTime? ToUtc,
    IReadOnlySet<ExportFormat> Formats, string TargetFolder);

public enum ExportFormat { Pst, Mbox, Eml, Csv }

public record ExportFailure(string Subject, string FolderPath, string Reason);
public record ExportProgress(string Stage, string Detail, int Done, int Total);
public record ExportResult(string OutputFolder, int Saved, int Total, IReadOnlyList<ExportFailure> Failures, IReadOnlyList<string> Files, long Bytes);

/// <summary>A message that cannot be fetched; the export carries on without it.</summary>
public class MessageUnavailableException(string reason) : Exception(reason);

/// <summary>One page of a folder, oldest first. "After" is the time to go back to if listing stops here.</summary>
public record MailPage(IReadOnlyList<MessageInfo> Messages, DateTime? After);

public interface IMailSource
{
    Activity? Activity { set; }
    /// <summary>Things worth telling the person that didn't stop a message from being copied.</summary>
    IReadOnlyCollection<ExportFailure> Notes => [];
    Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken ct);
    IAsyncEnumerable<MailPage> ListAsync(MailFolder folder, DateTime? fromUtc, DateTime? toUtc, CancellationToken ct);
    Task DownloadAsync(string messageId, Stream destination, CancellationToken ct);
}
