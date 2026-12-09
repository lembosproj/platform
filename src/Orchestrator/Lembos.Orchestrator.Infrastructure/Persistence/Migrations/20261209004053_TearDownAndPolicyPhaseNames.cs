using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TearDownAndPolicyPhaseNames : Migration
    {
        // The stored names of two closed sets changed: an instance is torn down, not terminated, and a policy's phase
        // says when it is asked. Each value keeps its meaning, so the rows move to the new name; a policy step's
        // report holds the phases it asked, and each verdict's, as JSON strings.
        private static readonly (string Old, string New)[] Lifecycles =
            [("Terminating", "TearingDown"), ("Terminated", "TornDown")];

        private static readonly (string Old, string New)[] Phases =
        [
            ("PlanTime", "OnPlan"), ("PreDeploy", "BeforeDeploy"), ("PromotionTime", "OnRelease"),
            ("DecommissionTime", "BeforeTeardown")
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => Move(migrationBuilder, toNew: true);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => Move(migrationBuilder, toNew: false);

        private static void Move(MigrationBuilder migrationBuilder, bool toNew)
        {
            foreach (var (oldName, newName) in Lifecycles)
            {
                var (from, to) = toNew ? (oldName, newName) : (newName, oldName);
                migrationBuilder.Sql($"""UPDATE "Instances" SET "Lifecycle" = '{to}' WHERE "Lifecycle" = '{from}';""");
            }

            foreach (var (oldName, newName) in Phases)
            {
                var (from, to) = toNew ? (oldName, newName) : (newName, oldName);
                migrationBuilder.Sql(
                    $"""UPDATE "PolicyVersions" SET "EvaluationPhase" = '{to}' WHERE "EvaluationPhase" = '{from}';""");
                migrationBuilder.Sql(
                    $"""
                     UPDATE "StepExecutions" SET "Report" = replace("Report", '"{from}"', '"{to}"')
                     WHERE "Type" = 'EvaluatePolicy' AND "Report" LIKE '%"{from}"%';
                     """);
            }
        }
    }
}
