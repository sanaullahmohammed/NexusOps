using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexusOps.WorkflowOrchestrator.OrderAction.Migrations
{
    /// <inheritdoc />
    public partial class AddExecutionDetailAndReconciliationReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExecutionDetail",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReconciliationReason",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExecutionDetail",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "ReconciliationReason",
                table: "OrderActionSagaState");
        }
    }
}
