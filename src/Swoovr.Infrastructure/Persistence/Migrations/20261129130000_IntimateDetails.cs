using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D473 part 2 (#663 §2): intimate profile details. Adds Connections only per detail (only a sealed, restricted value may
    /// have it, checked by the database), the member's "Show me intimate details" switch (off), and the one new free-text
    /// detail id to content_removal_guard() (regenerated whole from RestrictedDetails, only the list changes). Intimate values
    /// use the existing sealed column and the existing consent table (category "intimate"). Down removes every intimate
    /// value and ends any active intimate consent ("feature-removed"; the record is then purged on the 24-month schedule),
    /// restores the RestrictedDetails guard, and drops the new objects.
    /// </summary>
    public partial class IntimateDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "connections_only",
                table: "profile_attribute_values",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "show_intimate_details",
                table: "member_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_profile_attribute_values_connections_only",
                table: "profile_attribute_values",
                sql: "NOT connections_only OR sealed_value IS NOT NULL");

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
                      'ethnicity-own-words','cultural-background','cultural-traditions','religion-own-words','spirituality-own-words','institution','employer',
                      'intimate-piercing-details'))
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

            // Intimate values mean nothing without this release; they are removed, never left behind unreadable.
            migrationBuilder.Sql("DELETE FROM profile_attribute_values WHERE attribute_id IN ('penis-length','penis-girth','circumcision','cup-size','band-size','chest','waist','hips','buttocks','pubic-hair','intimate-piercings','intimate-piercing-details');");
            migrationBuilder.Sql("UPDATE restricted_detail_consents SET withdrawn_at = now(), withdrawn_reason = 'feature-removed' WHERE category = 'intimate' AND withdrawn_at IS NULL;");

            migrationBuilder.DropCheckConstraint(
                name: "ck_profile_attribute_values_connections_only",
                table: "profile_attribute_values");

            migrationBuilder.DropColumn(
                name: "connections_only",
                table: "profile_attribute_values");

            migrationBuilder.DropColumn(
                name: "show_intimate_details",
                table: "member_profiles");
        }
    }
}
