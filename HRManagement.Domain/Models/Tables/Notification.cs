namespace HRManagement.Domain.Models.Tables;

public class Notification : BaseTable
{
    public int Id { get; private set; }
    public string Module { get; private set; } = string.Empty;
    public string Type { get; private set; } = string.Empty;
    public int RecipientEmployeeId { get; private set; }
    public int? SenderEmployeeId { get; private set; }
    public int? ReferenceId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public string? ActionUrl { get; private set; }
    public bool IsRead { get; private set; }
    public DateTime? ReadDate { get; private set; }
    public bool EmailSent { get; private set; }
    public string? EmailRecipient { get; private set; }

    protected Notification() { }

    public Notification(
        string module,
        string type,
        int recipientEmployeeId,
        int? senderEmployeeId,
        int? referenceId,
        string title,
        string message,
        string? actionUrl,
        bool emailSent,
        string? emailRecipient,
        int actionerId)
    {
        Module = module;
        Type = type;
        RecipientEmployeeId = recipientEmployeeId;
        SenderEmployeeId = senderEmployeeId;
        ReferenceId = referenceId;
        Title = title;
        Message = message;
        ActionUrl = actionUrl;
        IsRead = false;
        ReadDate = null;
        EmailSent = emailSent;
        EmailRecipient = emailRecipient;

        MarkAsCreated(actionerId);
        MarkAsModified(actionerId);
    }

    public void MarkAsRead(int actionerId)
    {
        if (!IsRead)
        {
            IsRead = true;
            ReadDate = DateTime.UtcNow.AddHours(7);
        }

        MarkAsModified(actionerId);
    }
}
