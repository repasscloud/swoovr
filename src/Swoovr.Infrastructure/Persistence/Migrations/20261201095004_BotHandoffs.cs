using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BotHandoffs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "handoff_id",
                table: "bot_conversation_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pending_question_message_id",
                table: "bot_conversation_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bot_handoffs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bot_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    flow_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    node_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    question = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    question_message_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    assignee_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    replied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    question_erased_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_handoffs", x => x.id);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_accounts_assignee_id",
                        column: x => x.assignee_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_accounts_bot_account_id",
                        column: x => x.bot_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_accounts_member_account_id",
                        column: x => x.member_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bot_handoffs_conversations_conversation_id",
                        column: x => x.conversation_id,
                        principalTable: "conversations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_assignee_id",
                table: "bot_handoffs",
                column: "assignee_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_bot_account_id",
                table: "bot_handoffs",
                column: "bot_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_member_account_id",
                table: "bot_handoffs",
                column: "member_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_one_open",
                table: "bot_handoffs",
                column: "conversation_id",
                unique: true,
                filter: "status IN ('Pending', 'Assigned')");

            migrationBuilder.CreateIndex(
                name: "ix_bot_handoffs_status_created_at",
                table: "bot_handoffs",
                columns: new[] { "status", "created_at" });
            // PR 785 review: a Swoovr team reply (StaffReply, sent from the bot's side) is removable through content removal like any
            // text; the guard is regenerated whole from IntimateDetails with only the message kind list changed.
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
                    AND EXISTS(SELECT 1 FROM messages m WHERE m.id=NEW.message_id AND m.sender_account_id=NEW.subject_account_id AND m.kind IN ('Text','Meetup','Location','StaffReply')))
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
            // Restores the IntimateDetails guard (no StaffReply).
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
            migrationBuilder.DropTable(
                name: "bot_handoffs");

            migrationBuilder.DropColumn(
                name: "handoff_id",
                table: "bot_conversation_states");

            migrationBuilder.DropColumn(
                name: "pending_question_message_id",
                table: "bot_conversation_states");
        }
    }
}
