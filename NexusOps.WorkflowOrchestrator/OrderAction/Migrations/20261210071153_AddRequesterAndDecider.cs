using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NexusOps.WorkflowOrchestrator.OrderAction.Migrations
{
    /// <inheritdoc />
    public partial class AddRequesterAndDecider : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DecidedByIssuer",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecidedByName",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecidedBySubject",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedByIssuer",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedByName",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedBySubject",
                table: "OrderActionSagaState",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DecidedByIssuer",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "DecidedByName",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "DecidedBySubject",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "RequestedByIssuer",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "RequestedByName",
                table: "OrderActionSagaState");

            migrationBuilder.DropColumn(
                name: "RequestedBySubject",
                table: "OrderActionSagaState");
        }
    }
}
