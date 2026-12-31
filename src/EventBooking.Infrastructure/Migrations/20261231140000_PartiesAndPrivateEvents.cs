using EventBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EventBooking.Infrastructure.Migrations
{
    /// <summary>Parties: tickets, passes or invites, and private (invite-only) events.</summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261231140000_PartiesAndPrivateEvents")]
    public partial class PartiesAndPrivateEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AdmissionType",
                table: "events",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Ticket");

            migrationBuilder.AddColumn<bool>(
                name: "IsPrivate",
                table: "events",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AdmissionType", table: "events");
            migrationBuilder.DropColumn(name: "IsPrivate", table: "events");
        }
    }
}
