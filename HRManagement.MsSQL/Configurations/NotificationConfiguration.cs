using HRManagement.Domain.Models.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HRManagement.MsSQL.Configurations;

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications");
        builder.HasKey(e => e.Id);
        builder.Ignore(e => e.User);

        builder.Property(e => e.Id).HasColumnName("notif_id");
        builder.Property(e => e.Module).HasColumnName("notif_module").HasMaxLength(50).IsRequired();
        builder.Property(e => e.Type).HasColumnName("notif_type").HasMaxLength(80).IsRequired();
        builder.Property(e => e.RecipientEmployeeId).HasColumnName("notif_recipient_employee_id").IsRequired();
        builder.Property(e => e.SenderEmployeeId).HasColumnName("notif_sender_employee_id");
        builder.Property(e => e.ReferenceId).HasColumnName("notif_reference_id");
        builder.Property(e => e.Title).HasColumnName("notif_title").HasMaxLength(200).IsRequired();
        builder.Property(e => e.Message).HasColumnName("notif_message").HasMaxLength(500).IsRequired();
        builder.Property(e => e.ActionUrl).HasColumnName("notif_action_url").HasMaxLength(300);
        builder.Property(e => e.IsRead).HasColumnName("notif_is_read").IsRequired();
        builder.Property(e => e.ReadDate).HasColumnName("notif_read_date");
        builder.Property(e => e.EmailSent).HasColumnName("notif_email_sent").IsRequired();
        builder.Property(e => e.EmailRecipient).HasColumnName("notif_email_recipient").HasMaxLength(256);

        builder.Property(e => e.IsDeleted).HasColumnName("notif_is_deleted").IsRequired();
        builder.Property(e => e.CreatedBy).HasColumnName("notif_created_by").IsRequired();
        builder.Property(e => e.CreatedUtcDate).HasColumnName("notif_created_date").IsRequired();
        builder.Property(e => e.ModifiedBy).HasColumnName("notif_modified_by").IsRequired();
        builder.Property(e => e.ModifiedUtcDate).HasColumnName("notif_modified_date").IsRequired();
    }
}
