using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class NoticeTranslationConfiguration : IEntityTypeConfiguration<NoticeTranslation>
{
    public void Configure(EntityTypeBuilder<NoticeTranslation> builder)
    {
        builder.ToTable("notice_translations");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.NoticeVersion).IsRequired();
        builder.Property(item => item.Language).IsRequired().HasMaxLength(5);
        builder.Property(item => item.TranslatedTitle).IsRequired().HasMaxLength(200);
        builder.Property(item => item.TranslatedContent).IsRequired().HasMaxLength(15000);
        builder.Property(item => item.CreatedAt).IsRequired();

        builder.HasOne(item => item.Notice)
            .WithMany(notice => notice.Translations)
            .HasForeignKey(item => item.OperationalNoticeId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(item => new { item.OperationalNoticeId, item.NoticeVersion, item.Language })
            .IsUnique();
    }
}
