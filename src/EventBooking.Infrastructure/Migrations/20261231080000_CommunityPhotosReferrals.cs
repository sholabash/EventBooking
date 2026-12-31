using System;
using EventBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EventBooking.Infrastructure.Migrations
{
    /// <summary>
    /// Communities (follow + chat), event photos, "what to expect", event series (next edition),
    /// complimentary tickets, host referrals and Partner API keys.
    /// Every new column is nullable or has a default, so the previous version of the API keeps
    /// working against this schema (safe to deploy the database first).
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261231080000_CommunityPhotosReferrals")]
    public partial class CommunityPhotosReferrals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ---- events: series (community carries over), next edition, what to expect ----
            migrationBuilder.AddColumn<Guid>(
                name: "SeriesId",
                table: "events",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Every existing event starts its own series.
            migrationBuilder.Sql("UPDATE events SET \"SeriesId\" = \"Id\";");

            migrationBuilder.AddColumn<Guid>(
                name: "PreviousEditionId",
                table: "events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WhatToExpect",
                table: "events",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_events_SeriesId",
                table: "events",
                column: "SeriesId");

            // ---- orders: complimentary tickets ----
            migrationBuilder.AddColumn<bool>(
                name: "IsComplimentary",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // ---- users: referrals ----
            migrationBuilder.AddColumn<string>(
                name: "ReferralCode",
                table: "users",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReferredByUserId",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_users_ReferralCode",
                table: "users",
                column: "ReferralCode",
                unique: true,
                filter: "\"ReferralCode\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_users_ReferredByUserId",
                table: "users",
                column: "ReferredByUserId");

            // ---- new tables ----
            migrationBuilder.CreateTable(
                name: "event_follows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SeriesId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    FollowedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_event_follows", x => x.Id));

            migrationBuilder.CreateIndex(
                name: "IX_event_follows_SeriesId_UserId",
                table: "event_follows",
                columns: new[] { "SeriesId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_event_follows_UserId",
                table: "event_follows",
                column: "UserId");

            migrationBuilder.CreateTable(
                name: "chat_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SeriesId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Body = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    SentAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DeletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_chat_messages", x => x.Id));

            migrationBuilder.CreateIndex(
                name: "IX_chat_messages_SeriesId_SentAtUtc",
                table: "chat_messages",
                columns: new[] { "SeriesId", "SentAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_chat_messages_UserId_SentAtUtc",
                table: "chat_messages",
                columns: new[] { "UserId", "SentAtUtc" });

            migrationBuilder.CreateTable(
                name: "event_photos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Data = table.Column<byte[]>(type: "bytea", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    UploadedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_event_photos", x => x.Id));

            migrationBuilder.CreateIndex(
                name: "IX_event_photos_EventId_SortOrder",
                table: "event_photos",
                columns: new[] { "EventId", "SortOrder" });

            migrationBuilder.CreateTable(
                name: "api_keys",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Prefix = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: false),
                    KeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastUsedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_api_keys", x => x.Id));

            migrationBuilder.CreateIndex(
                name: "IX_api_keys_KeyHash",
                table: "api_keys",
                column: "KeyHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_api_keys_OrganizerId",
                table: "api_keys",
                column: "OrganizerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "api_keys");
            migrationBuilder.DropTable(name: "event_photos");
            migrationBuilder.DropTable(name: "chat_messages");
            migrationBuilder.DropTable(name: "event_follows");
            migrationBuilder.DropIndex(name: "IX_users_ReferralCode", table: "users");
            migrationBuilder.DropIndex(name: "IX_users_ReferredByUserId", table: "users");
            migrationBuilder.DropColumn(name: "ReferralCode", table: "users");
            migrationBuilder.DropColumn(name: "ReferredByUserId", table: "users");
            migrationBuilder.DropColumn(name: "IsComplimentary", table: "orders");
            migrationBuilder.DropIndex(name: "IX_events_SeriesId", table: "events");
            migrationBuilder.DropColumn(name: "SeriesId", table: "events");
            migrationBuilder.DropColumn(name: "PreviousEditionId", table: "events");
            migrationBuilder.DropColumn(name: "WhatToExpect", table: "events");
        }
    }
}
