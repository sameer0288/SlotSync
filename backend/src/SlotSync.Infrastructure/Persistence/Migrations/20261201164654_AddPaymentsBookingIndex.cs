using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SlotSync.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentsBookingIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Payments_BookingId",
                table: "Payments",
                column: "BookingId")
                .Annotation("SqlServer:Include", new[] { "Status", "CreatedAtUtc", "RefundedAmountMinor" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Payments_BookingId",
                table: "Payments");
        }
    }
}
