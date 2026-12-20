using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Repairs;

// Internal composition seam. The caller owns the transaction and must roll it back on any denial.
// HTTP assignment retains its original command hash, receipt and native admission.
public interface IRepairAssignmentTransactionAdapter
{
    Task<RepairWorkflowResult> AssignInTransactionAsync(RepairItemAssignCommand command, CancellationToken token);
}
