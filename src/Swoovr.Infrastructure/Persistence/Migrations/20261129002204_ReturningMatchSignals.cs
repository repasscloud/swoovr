using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>D465 (#373): returning-member matches on a case, so a match on a member with an open case is never dropped.</summary>
    public partial class ReturningMatchSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<string>>(
                name: "match_signals",
                table: "moderation_cases",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            // Existing returning-member cases carry their match as a signal too.
            migrationBuilder.Sql("""
                UPDATE moderation_cases SET match_signals = ARRAY['identity'] WHERE system_flag = 'returning-terminated-identity';
                UPDATE moderation_cases SET match_signals = ARRAY['phone'] WHERE system_flag = 'returning-terminated-phone';
                UPDATE moderation_cases SET match_signals = ARRAY['email'] WHERE system_flag = 'returning-terminated';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "match_signals",
                table: "moderation_cases");
        }
    }
}
