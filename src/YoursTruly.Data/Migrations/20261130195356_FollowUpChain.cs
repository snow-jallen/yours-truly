using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YoursTruly.Data.Migrations
{
    /// <inheritdoc />
    public partial class FollowUpChain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FollowsBatchId",
                table: "MessageBatches",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MessageBatches_FollowsBatchId",
                table: "MessageBatches",
                column: "FollowsBatchId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MessageBatches_FollowsBatchId",
                table: "MessageBatches");

            migrationBuilder.DropColumn(
                name: "FollowsBatchId",
                table: "MessageBatches");
        }
    }
}
