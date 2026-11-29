using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Swoovr.Infrastructure.Persistence.Migrations;

/// <summary>
/// D476 (Q199, #656): a manual (staff) Photo Verified now ends 12 months after it was given, like the photo check (D427).
/// Data only: each standing manual award without an end gets one, 12 months after its grant (the profile's photo check
/// time, else the latest staff "applied" row, else now). DEFAULT: one already past its end is shown as ended at once
/// (PhotoVerificationPolicy.Current) and recorded as expired by the next retention run. Down clears only the ends this
/// set, as far as they can be told apart (manual, still verified).
/// </summary>
[DbContext(typeof(SwoovrDbContext))]
[Migration("20261129100000_PhotoManualExpiry")]
public sealed class PhotoManualExpiry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE member_profiles p
           SET photo_verified_until = coalesce(
                 p.photo_checked_at,
                 (SELECT max(o.at) FROM verification_overrides o WHERE o.account_id = p.account_id AND o.badge = 'PhotoVerified' AND o.applied),
                 now()) + interval '12 months'
         WHERE p.photo_manual AND p.photo_status = 'Verified' AND p.photo_verified_until IS NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE member_profiles SET photo_verified_until = NULL WHERE photo_manual AND photo_status = 'Verified';
        """);
}
