using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexusOps.WorkflowOrchestrator.OrderAction.Migrations
{
    /// <inheritdoc />
    public partial class AddApprovalDeadlineAndRejectionReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovalExpiresAt",
                table: "OrderActionSagaState",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderActionSagaState_CurrentState_RequestedAt",
                table: "OrderActionSagaState",
                columns: new[] { "CurrentState", "RequestedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OrderActionSagaState_CurrentState_RequestedAt",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "ApprovalExpiresAt",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                table: "OrderActionSagaState");
        }
    }
}
