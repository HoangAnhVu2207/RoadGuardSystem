using RoadGuardSystem.BusinessObjects.Clocks;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Repairs;
namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    // A persisted PM submission is materialized only when the SUP accepts that exact revision.
    // Never attribute the supervisor's decision to the proposing PM or issue nested receipts.
    internal async Task<RepairWorkflowResult> MaterializeLotItemAsync(NormalRepairLot revision, LotPin pin,
        Guid supervisor, string reason, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null || revision.State != "PENDING_APPROVAL")
            throw new InvalidOperationException("Pending revision and outer transaction required.");
        var project = revision.ProjectId;
        var pm = revision.SubmittedBy;
        try
        {
            await CurrentProducerAuthority(pm, UserRoleCode.ProjectManager, UserRoleCode.ProjectManager, project, ct);
            await CurrentProducerAuthority(supervisor, UserRoleCode.Supervisor, UserRoleCode.Supervisor, project, ct);
            var key = revision.Id.ToString("N");
            Guid packageId, itemId;
            string version;
            if (pin.ItemId is Guid existing && pin.PackageId is Guid package)
            {
                packageId = package;
                itemId = existing;
                version = pin.ItemVersion!;
                await GuardItemResource(project, packageId, itemId, ct);
                var item = await db.RepairItems.AsNoTracking().SingleAsync(x => x.Id == existing, ct);
                if (item.State == RepairItemState.ReadyToAssign)
                    return new(200, Value: (packageId, itemId), Version: version);
            }
            else
            {
                await GuardDefectResource(project, pin.DefectId, ct);
                var created = await CreatePackageCore(new(pm, UserRoleCode.ProjectManager, project,
                    new(pin.DefectId, pin.DefectVersion, [new("FORMAL_REPAIR", true, pin.Scope, pin.Plan.RepairPlan!)],
                        pin.Plan.RepairPlan!), key, pin.DefectVersion), ct);
                packageId = created.Id;
                var source = pin.Source.Kind == "POINT_MEASUREMENT" ?
                    new PointMeasuredSource(pin.Source.Kind, pin.Source.Id, pin.Source.Version!, pin.Source.ContentHash) : null;
                var proposed = await ProposeItemCore(new(pm, UserRoleCode.ProjectManager, project, packageId,
                    new(created.Outcome.Value.UnresolvedMandatoryObligationIds.Single(), "NORMAL", pin.Plan.RepairPlan!,
                        pin.Plan.ChecklistVersion!, pin.Plan.RepairPlan!, source), key, created.Outcome.Version), ct);
                itemId = proposed.Id;
                version = proposed.Outcome.Version;
            }
            await GuardDutyAssignee(supervisor, project, itemId, DeadlineClockKind.SupervisorInitialApproval, ct);
            var approved = await ApproveItemCore(new(supervisor, UserRoleCode.Supervisor, project, packageId, itemId,
                new(reason), key, version), ct);
            return new(201, Value: (packageId, itemId), Version: approved.Outcome.Version);
        }
        catch (Denied ex) { return ex.Result; }
    }
}
