using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexusOps.WorkflowOrchestrator.OrderAction.Migrations
{
    /// <inheritdoc />
    public partial class AddReconciledAtAndPersonalDataRemovedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PersonalDataRemovedAt",
                table: "OrderActionSagaState",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReconciledAt",
                table: "OrderActionSagaState",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PersonalDataRemovedAt",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "ReconciledAt",
                table: "OrderActionSagaState");
        }
    }
}
