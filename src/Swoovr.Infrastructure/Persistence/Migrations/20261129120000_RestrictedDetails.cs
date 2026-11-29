using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D473 (#663 part 1): restricted profile details. Adds the sealed value column (a restricted value is encrypted and its
    /// plain column holds only the JSON null), the consent records (no values, no account foreign key, kept at most 24
    /// months after they end) and the new free-text detail ids to content_removal_guard() (regenerated whole from
    /// ProfilePromptRemoval, only the list changes). Down deletes sealed values first, then drops the new objects and
    /// restores the ProfilePromptRemoval guard.
    /// </summary>
    public partial class RestrictedDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "sealed_value",
                table: "profile_attribute_values",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "restricted_detail_consents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    granted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    notice_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    withdrawn_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    withdrawn_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_restricted_detail_consents", x => x.id);
                    table.CheckConstraint("ck_restricted_detail_consents_withdrawal", "(withdrawn_at IS NULL) = (withdrawn_reason IS NULL)");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_profile_attribute_values_sealed",
                table: "profile_attribute_values",
                sql: "sealed_value IS NULL OR value = 'null'::jsonb");

            migrationBuilder.CreateIndex(
                name: "ix_restricted_detail_consents_account_id_category",
                table: "restricted_detail_consents",
                columns: new[] { "account_id", "category" },
                unique: true,
                filter: "withdrawn_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_restricted_detail_consents_withdrawn_at",
                table: "restricted_detail_consents",
                column: "withdrawn_at");

            migrationBuilder.Sql("""
        CREATE OR REPLACE FUNCTION content_removal_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP='TRUNCATE' THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
          IF TG_OP='DELETE' THEN
            IF OLD.sealed_snapshot IS NOT NULL OR OLD.evidence_disposed_at IS NULL OR NOT ban_case_disposal_safe(OLD.case_id)
              THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
            RETURN OLD;
          END IF;
          IF TG_OP='UPDATE' THEN
            IF ROW(NEW.id,NEW.case_id,NEW.report_id,NEW.subject_account_id,NEW.actor_account_id,NEW.field,NEW.mode_id,NEW.message_id,NEW.target,NEW.removed_at)
              IS DISTINCT FROM ROW(OLD.id,OLD.case_id,OLD.report_id,OLD.subject_account_id,OLD.actor_account_id,OLD.field,OLD.mode_id,OLD.message_id,OLD.target,OLD.removed_at)
              THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
            IF NEW.snapshot_hash IS NOT DISTINCT FROM OLD.snapshot_hash AND NEW.sealed_snapshot IS NOT DISTINCT FROM OLD.sealed_snapshot AND NEW.evidence_disposed_at IS NOT DISTINCT FROM OLD.evidence_disposed_at THEN RETURN NEW; END IF;
            IF OLD.sealed_snapshot IS NOT NULL AND NEW.sealed_snapshot IS NOT NULL
              AND OLD.evidence_disposed_at IS NULL AND NEW.evidence_disposed_at IS NULL AND NEW.snapshot_hash IS NOT DISTINCT FROM OLD.snapshot_hash
              AND octet_length(NEW.sealed_snapshot)>=29 AND get_byte(NEW.sealed_snapshot,0)>0
              AND get_byte(NEW.sealed_snapshot,0)<>get_byte(OLD.sealed_snapshot,0) THEN RETURN NEW; END IF;
            IF OLD.sealed_snapshot IS NOT NULL AND OLD.evidence_disposed_at IS NULL AND NEW.sealed_snapshot IS NULL
              AND octet_length(NEW.snapshot_hash)=0 AND NEW.evidence_disposed_at IS NOT NULL AND NEW.evidence_disposed_at>=OLD.removed_at
              AND NEW.evidence_disposed_at<=clock_timestamp()+interval '5 seconds'
              AND current_setting('transaction_isolation')='read committed'
              AND content_removal_content_disposal_safe(OLD.case_id) THEN RETURN NEW; END IF;
            RAISE EXCEPTION 'Content removal operation refused';
          END IF;
          IF NEW.id='00000000-0000-0000-0000-000000000000'::uuid
            OR NEW.actor_account_id='00000000-0000-0000-0000-000000000000'::uuid
            OR NEW.sealed_snapshot IS NULL OR NEW.evidence_disposed_at IS NOT NULL
            OR (NEW.target IS NOT NULL AND NEW.field NOT IN ('profile-detail','photo-caption'))
            OR octet_length(NEW.snapshot_hash)<>32 OR octet_length(NEW.sealed_snapshot)<29 OR get_byte(NEW.sealed_snapshot,0)=0
            OR NOT EXISTS(SELECT 1 FROM moderation_cases c JOIN reports r ON r.case_id=c.id
              WHERE c.id=NEW.case_id AND r.id=NEW.report_id AND c.subject_account_id=NEW.subject_account_id AND r.subject_account_id=NEW.subject_account_id
                AND c.evidence_purged_at IS NULL
                AND ((NEW.field='about' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot'))
                  OR (NEW.field='profile-detail' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot')
                    AND NEW.target IN ('ideal-first-date','deal-breakers','favourite-music','favourite-films','favourite-tv','occupation','communication-boundaries',
                      'prompt-weekend','prompt-looking-for','prompt-green-flag','prompt-ask-me','prompt-advice','prompt-learning','prompt-pleasures','prompt-together','prompt-friends-say','prompt-debate','prompt-best-at','prompt-collaborate',
                      'ethnicity-own-words','cultural-background','cultural-traditions','religion-own-words','spirituality-own-words','institution','employer'))
                  OR (NEW.field='photo-caption' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL
                    AND (r.subject_type IN ('Profile','Bot') OR (r.subject_type='Photo' AND lower(r.subject_ref)=NEW.target))
                    AND EXISTS(SELECT 1 FROM media_items i WHERE i.id::text=NEW.target AND i.account_id=NEW.subject_account_id))
                  OR (NEW.field='mode-about' AND NEW.mode_id IN ('dating','friends','activities','business') AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot'))
                  OR (NEW.field='picture-text' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot'))
                  OR (NEW.field='message' AND NEW.mode_id IS NULL AND NEW.message_id IS NOT NULL AND r.subject_type IN ('Message','Conversation')
                    AND EXISTS(SELECT 1 FROM messages m WHERE m.id=NEW.message_id AND m.sender_account_id=NEW.subject_account_id AND m.kind IN ('Text','Meetup','Location')))
                  OR (NEW.field='meetup-venue' AND NEW.mode_id IS NULL AND NEW.message_id IS NOT NULL AND r.subject_type IN ('Message','Conversation')
                    AND EXISTS(SELECT 1 FROM messages m JOIN meetups p ON p.id=m.meetup_id AND p.message_id=m.id
                      WHERE m.id=NEW.message_id AND m.sender_account_id=NEW.subject_account_id AND m.kind='Meetup' AND p.proposer_account_id=NEW.subject_account_id))))
            THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
          RETURN NEW;
        END $$;
        """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
        CREATE OR REPLACE FUNCTION content_removal_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP='TRUNCATE' THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
          IF TG_OP='DELETE' THEN
            IF OLD.sealed_snapshot IS NOT NULL OR OLD.evidence_disposed_at IS NULL OR NOT ban_case_disposal_safe(OLD.case_id)
              THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
            RETURN OLD;
          END IF;
          IF TG_OP='UPDATE' THEN
            IF ROW(NEW.id,NEW.case_id,NEW.report_id,NEW.subject_account_id,NEW.actor_account_id,NEW.field,NEW.mode_id,NEW.message_id,NEW.target,NEW.removed_at)
              IS DISTINCT FROM ROW(OLD.id,OLD.case_id,OLD.report_id,OLD.subject_account_id,OLD.actor_account_id,OLD.field,OLD.mode_id,OLD.message_id,OLD.target,OLD.removed_at)
              THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
            IF NEW.snapshot_hash IS NOT DISTINCT FROM OLD.snapshot_hash AND NEW.sealed_snapshot IS NOT DISTINCT FROM OLD.sealed_snapshot AND NEW.evidence_disposed_at IS NOT DISTINCT FROM OLD.evidence_disposed_at THEN RETURN NEW; END IF;
            IF OLD.sealed_snapshot IS NOT NULL AND NEW.sealed_snapshot IS NOT NULL
              AND OLD.evidence_disposed_at IS NULL AND NEW.evidence_disposed_at IS NULL AND NEW.snapshot_hash IS NOT DISTINCT FROM OLD.snapshot_hash
              AND octet_length(NEW.sealed_snapshot)>=29 AND get_byte(NEW.sealed_snapshot,0)>0
              AND get_byte(NEW.sealed_snapshot,0)<>get_byte(OLD.sealed_snapshot,0) THEN RETURN NEW; END IF;
            IF OLD.sealed_snapshot IS NOT NULL AND OLD.evidence_disposed_at IS NULL AND NEW.sealed_snapshot IS NULL
              AND octet_length(NEW.snapshot_hash)=0 AND NEW.evidence_disposed_at IS NOT NULL AND NEW.evidence_disposed_at>=OLD.removed_at
              AND NEW.evidence_disposed_at<=clock_timestamp()+interval '5 seconds'
              AND current_setting('transaction_isolation')='read committed'
              AND content_removal_content_disposal_safe(OLD.case_id) THEN RETURN NEW; END IF;
            RAISE EXCEPTION 'Content removal operation refused';
          END IF;
          IF NEW.id='00000000-0000-0000-0000-000000000000'::uuid
            OR NEW.actor_account_id='00000000-0000-0000-0000-000000000000'::uuid
            OR NEW.sealed_snapshot IS NULL OR NEW.evidence_disposed_at IS NOT NULL
            OR (NEW.target IS NOT NULL AND NEW.field NOT IN ('profile-detail','photo-caption'))
            OR octet_length(NEW.snapshot_hash)<>32 OR octet_length(NEW.sealed_snapshot)<29 OR get_byte(NEW.sealed_snapshot,0)=0
            OR NOT EXISTS(SELECT 1 FROM moderation_cases c JOIN reports r ON r.case_id=c.id
              WHERE c.id=NEW.case_id AND r.id=NEW.report_id AND c.subject_account_id=NEW.subject_account_id AND r.subject_account_id=NEW.subject_account_id
                AND c.evidence_purged_at IS NULL
                AND ((NEW.field='about' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot'))
                  OR (NEW.field='profile-detail' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot')
                    AND NEW.target IN ('ideal-first-date','deal-breakers','favourite-music','favourite-films','favourite-tv','occupation','communication-boundaries',
                      'prompt-weekend','prompt-looking-for','prompt-green-flag','prompt-ask-me','prompt-advice','prompt-learning','prompt-pleasures','prompt-together','prompt-friends-say','prompt-debate','prompt-best-at','prompt-collaborate'))
                  OR (NEW.field='photo-caption' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL
                    AND (r.subject_type IN ('Profile','Bot') OR (r.subject_type='Photo' AND lower(r.subject_ref)=NEW.target))
                    AND EXISTS(SELECT 1 FROM media_items i WHERE i.id::text=NEW.target AND i.account_id=NEW.subject_account_id))
                  OR (NEW.field='mode-about' AND NEW.mode_id IN ('dating','friends','activities','business') AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot'))
                  OR (NEW.field='picture-text' AND NEW.mode_id IS NULL AND NEW.message_id IS NULL AND r.subject_type IN ('Profile','Bot'))
                  OR (NEW.field='message' AND NEW.mode_id IS NULL AND NEW.message_id IS NOT NULL AND r.subject_type IN ('Message','Conversation')
                    AND EXISTS(SELECT 1 FROM messages m WHERE m.id=NEW.message_id AND m.sender_account_id=NEW.subject_account_id AND m.kind IN ('Text','Meetup','Location')))
                  OR (NEW.field='meetup-venue' AND NEW.mode_id IS NULL AND NEW.message_id IS NOT NULL AND r.subject_type IN ('Message','Conversation')
                    AND EXISTS(SELECT 1 FROM messages m JOIN meetups p ON p.id=m.meetup_id AND p.message_id=m.id
                      WHERE m.id=NEW.message_id AND m.sender_account_id=NEW.subject_account_id AND m.kind='Meetup' AND p.proposer_account_id=NEW.subject_account_id))))
            THEN RAISE EXCEPTION 'Content removal operation refused'; END IF;
          RETURN NEW;
        END $$;
        """);

            // A sealed value means nothing without this column; it is removed, never left as an empty answer.
            migrationBuilder.Sql("DELETE FROM profile_attribute_values WHERE sealed_value IS NOT NULL;");

            migrationBuilder.DropTable(
                name: "restricted_detail_consents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_profile_attribute_values_sealed",
                table: "profile_attribute_values");

            migrationBuilder.DropColumn(
                name: "sealed_value",
                table: "profile_attribute_values");
        }
    }
}
