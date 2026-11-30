using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class NoticeTargetConfiguration : IEntityTypeConfiguration<NoticeTarget>
{
    public void Configure(EntityTypeBuilder<NoticeTarget> builder)
    {
        builder.ToTable("notice_targets", table =>
        {
            table.HasCheckConstraint(
                "CK_notice_targets_exclusive_target",
                "([BuildingId] IS NOT NULL AND [RoomId] IS NULL) OR ([BuildingId] IS NULL AND [RoomId] IS NOT NULL)");
        });

        builder.HasKey(target => target.Id);

        builder.HasOne(target => target.Notice)
            .WithMany(notice => notice.Targets)
            .HasForeignKey(target => target.OperationalNoticeId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(target => target.Building)
            .WithMany()
            .HasForeignKey(target => target.BuildingId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(target => target.Room)
            .WithMany()
            .HasForeignKey(target => target.RoomId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(target => new { target.OperationalNoticeId, target.BuildingId })
            .IsUnique()
            .HasFilter("[BuildingId] IS NOT NULL");

        builder.HasIndex(target => new { target.OperationalNoticeId, target.RoomId })
            .IsUnique()
            .HasFilter("[RoomId] IS NOT NULL");
    }
}
