using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Swoovr.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D466 (#543, #431 §4): a chat photo sent from an album records the album photo it was copied from and the album. The guard
    /// keeps the source fixed once set, and keeps a copy of an explicit (or albums-only) photo explicit for good: it can't be
    /// inserted as standard or lowered later, so it never skips the per-view gate (D451, 182.4).
    /// </summary>
    public partial class AlbumChatPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "source_album_id",
                table: "media_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_media_id",
                table: "media_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION media_inherited_rating_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP='UPDATE' THEN
                    IF NEW.source_media_id IS DISTINCT FROM OLD.source_media_id OR NEW.source_album_id IS DISTINCT FROM OLD.source_album_id
                      THEN RAISE EXCEPTION 'Chat copy source is fixed'; END IF;
                    IF OLD.source_media_id IS NOT NULL AND OLD.content_rating='Explicit' AND NEW.content_rating IS DISTINCT FROM 'Explicit'
                      THEN RAISE EXCEPTION 'Inherited explicit rating can''t be lowered'; END IF;
                  ELSIF NEW.source_media_id IS NOT NULL AND NEW.content_rating IS DISTINCT FROM 'Explicit'
                    AND EXISTS (SELECT 1 FROM media_items s WHERE s.id=NEW.source_media_id AND (s.content_rating='Explicit' OR s.album_only))
                    THEN RAISE EXCEPTION 'Inherited explicit rating can''t be lowered';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER media_inherited_rating_guard BEFORE INSERT OR UPDATE OF content_rating, source_media_id, source_album_id ON media_items
                  FOR EACH ROW EXECUTE FUNCTION media_inherited_rating_guard();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS media_inherited_rating_guard ON media_items;
                DROP FUNCTION IF EXISTS media_inherited_rating_guard();
                """);

            migrationBuilder.DropColumn(
                name: "source_album_id",
                table: "media_items");

            migrationBuilder.DropColumn(
                name: "source_media_id",
                table: "media_items");
        }
    }
}
