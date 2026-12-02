using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 818 (D539): members' social links and websites, their per-mode choices, staff decisions and platform restrictions.
/// One link per platform per member; one open restriction per member and platform. Everything goes with the account.
/// </summary>
public static class SocialLinkModel
{
    public static void AddSocialLinks(this ModelBuilder model)
    {
        model.Entity<SocialLink>(e =>
        {
            e.ToTable("social_links");
            e.Property(x => x.Platform).HasMaxLength(32); e.Property(x => x.Url).HasMaxLength(SocialLinkPolicy.UrlMax); e.Property(x => x.Handle).HasMaxLength(SocialLinkPolicy.HandleMax);
            e.Property(x => x.ReasonCode).HasMaxLength(32); e.Property(x => x.AppealText).HasMaxLength(SocialLinkPolicy.AppealMax);
            e.HasIndex(x => new { x.AccountId, x.Platform }).IsUnique();
            e.HasIndex(x => new { x.Status, x.SubmittedAt });
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Modes).WithOne().HasForeignKey(m => m.LinkId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Revision).IsConcurrencyToken();
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_social_links_https", "url LIKE 'https://%'");
                t.HasCheckConstraint("ck_social_links_published", "status <> 'Approved' OR approved_revision = revision");
            });
        });
        model.Entity<SocialLinkMode>(e =>
        {
            e.ToTable("social_link_modes");
            e.HasKey(x => new { x.LinkId, x.ModeId }); e.Property(x => x.ModeId).HasMaxLength(32);
        });
        model.Entity<SocialLinkDecision>(e =>
        {
            e.ToTable("social_link_decisions");
            e.Property(x => x.Platform).HasMaxLength(32); e.Property(x => x.Action).HasMaxLength(32); e.Property(x => x.ReasonCode).HasMaxLength(32);
            e.Property(x => x.Note).HasMaxLength(SocialLinkPolicy.NoteMax);
            e.HasIndex(x => new { x.AccountId, x.Platform, x.At }); e.HasIndex(x => x.LinkId);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SocialPlatformRestriction>(e =>
        {
            e.ToTable("social_platform_restrictions");
            e.Property(x => x.Platform).HasMaxLength(32); e.Property(x => x.ReasonCode).HasMaxLength(32);
            e.Property(x => x.Note).HasMaxLength(SocialLinkPolicy.NoteMax); e.Property(x => x.LiftReason).HasMaxLength(SocialLinkPolicy.NoteMax);
            e.HasIndex(x => new { x.AccountId, x.Platform }, "ix_social_platform_restrictions_open").IsUnique().HasFilter("lifted_at IS NULL");
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
