using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YoursTruly.Data.Migrations
{
    /// <inheritdoc />
    public partial class DeliveryQuotaIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_MessageDeliveries_Channel_Status_SentAt",
                table: "MessageDeliveries",
                columns: new[] { "Channel", "Status", "SentAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MessageDeliveries_Channel_Status_SentAt",
                table: "MessageDeliveries");
        }
    }
}
