using System;
using EventBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EventBooking.Infrastructure.Migrations
{
    /// <summary>
    /// Squad tickets, fair resale and event categories.
    /// Every new column is nullable or has a default, so the previous version of the API keeps
    /// working against this schema (safe to deploy the database first).
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261231070000_SquadsResaleCategories")]
    public partial class SquadsResaleCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ---- events: category (existing events become 'Other') ----
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "events",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Other");

            migrationBuilder.CreateIndex(
                name: "IX_events_Status_Category_StartsAtUtc",
                table: "events",
                columns: new[] { "Status", "Category", "StartsAtUtc" });

            // ---- orders: squads + resale ----
            migrationBuilder.AddColumn<decimal>(
                name: "ResaleRefundedAmount",
                table: "orders",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "ResaleTicketId",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SquadCode",
                table: "orders",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SquadPoolOrderId",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_orders_ResaleTicketId",
                table: "orders",
                column: "ResaleTicketId",
                filter: "\"ResaleTicketId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_orders_SquadCode",
                table: "orders",
                column: "SquadCode",
                filter: "\"SquadCode\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_resale_refund_within_total",
                table: "orders",
                sql: "\"ResaleRefundedAmount\" >= 0 AND \"ResaleRefundedAmount\" <= \"Total\"");

            // ---- tickets: resale listing + seller payout ----
            migrationBuilder.AddColumn<DateTime>(
                name: "ListedAtUtc",
                table: "tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ResaleOrderId",
                table: "tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResoldAtUtc",
                table: "tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SellerPaidOutAtUtc",
                table: "tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SellerPayoutStartedAtUtc",
                table: "tickets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_tickets_EventId_TierId_Status_ListedAtUtc",
                table: "tickets",
                columns: new[] { "EventId", "TierId", "Status", "ListedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_tickets_EventId_TierId_Status_ListedAtUtc", table: "tickets");
            migrationBuilder.DropColumn(name: "ListedAtUtc", table: "tickets");
            migrationBuilder.DropColumn(name: "ResaleOrderId", table: "tickets");
            migrationBuilder.DropColumn(name: "ResoldAtUtc", table: "tickets");
            migrationBuilder.DropColumn(name: "SellerPaidOutAtUtc", table: "tickets");
            migrationBuilder.DropColumn(name: "SellerPayoutStartedAtUtc", table: "tickets");

            migrationBuilder.DropCheckConstraint(name: "ck_orders_resale_refund_within_total", table: "orders");
            migrationBuilder.DropIndex(name: "IX_orders_ResaleTicketId", table: "orders");
            migrationBuilder.DropIndex(name: "IX_orders_SquadCode", table: "orders");
            migrationBuilder.DropColumn(name: "ResaleRefundedAmount", table: "orders");
            migrationBuilder.DropColumn(name: "ResaleTicketId", table: "orders");
            migrationBuilder.DropColumn(name: "SquadCode", table: "orders");
            migrationBuilder.DropColumn(name: "SquadPoolOrderId", table: "orders");

            migrationBuilder.DropIndex(name: "IX_events_Status_Category_StartsAtUtc", table: "events");
            migrationBuilder.DropColumn(name: "Category", table: "events");
        }
    }
}
