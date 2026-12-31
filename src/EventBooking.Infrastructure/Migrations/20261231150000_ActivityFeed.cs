using System;
using EventBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EventBooking.Infrastructure.Migrations
{
    /// <summary>Admin activity feed: every important change users make, and when each admin last looked.</summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261231150000_ActivityFeed")]
    public partial class ActivityFeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "activity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Area = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Summary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    EventId = table.Column<Guid>(type: "uuid", nullable: true),
                    Important = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_activity", x => x.Id));

            migrationBuilder.CreateIndex(name: "IX_activity_ActorUserId", table: "activity", column: "ActorUserId");
            migrationBuilder.CreateIndex(name: "IX_activity_AtUtc", table: "activity", column: "AtUtc");
            migrationBuilder.CreateIndex(name: "IX_activity_EventId", table: "activity", column: "EventId");

            migrationBuilder.AddColumn<DateTime>(
                name: "ActivitySeenAtUtc",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "activity");
            migrationBuilder.DropColumn(name: "ActivitySeenAtUtc", table: "users");
        }
    }
}
