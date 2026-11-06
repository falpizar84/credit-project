using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Crm.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RiskMatrixRuleRestrictDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "risk_matrix_rules_rule_id_fkey",
                table: "risk_matrix_rules");

            migrationBuilder.AddForeignKey(
                name: "risk_matrix_rules_rule_id_fkey",
                table: "risk_matrix_rules",
                column: "risk_rule_id",
                principalTable: "risk_rules",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "risk_matrix_rules_rule_id_fkey",
                table: "risk_matrix_rules");

            migrationBuilder.AddForeignKey(
                name: "risk_matrix_rules_rule_id_fkey",
                table: "risk_matrix_rules",
                column: "risk_rule_id",
                principalTable: "risk_rules",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
