using System;
using EventBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EventBooking.Infrastructure.Migrations
{
    /// <summary>Send a ticket to a friend: share links on tickets, and who a ticket came from.</summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261231120000_TicketSharing")]
    public partial class TicketSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ShareTokenHash",
                table: "tickets",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ShareStartedAtUtc",
                table: "tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReceivedFromUserId",
                table: "tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReceivedAtUtc",
                table: "tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_tickets_ShareTokenHash",
                table: "tickets",
                column: "ShareTokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_tickets_ShareTokenHash", table: "tickets");
            migrationBuilder.DropColumn(name: "ShareTokenHash", table: "tickets");
            migrationBuilder.DropColumn(name: "ShareStartedAtUtc", table: "tickets");
            migrationBuilder.DropColumn(name: "ReceivedFromUserId", table: "tickets");
            migrationBuilder.DropColumn(name: "ReceivedAtUtc", table: "tickets");
        }
    }
}
