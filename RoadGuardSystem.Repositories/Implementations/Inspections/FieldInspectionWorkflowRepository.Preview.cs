using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.Repositories.Inspections;
namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    // Read/lock validation only: shares the exact task construction and admission path, without Save/Emit.
    public async Task<FieldWorkflowResultFact> PreviewCreateInTransactionAsync(FieldWorkflowCommand command,
        Func<CancellationToken, Task<bool>> projectGuard, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null || command.Action != "create")
            throw new InvalidOperationException("Caller-owned FIELD create preview transaction required.");
        try
        {
            await GuardAsync(command, projectGuard, cancellationToken);
            await PrepareCreateAsync(command, clock.GetUtcNow(), cancellationToken);
            return new(200);
        }
        catch (Denied error) { return error.Result; }
        catch (ArgumentException) { return new(400, "validation_error"); }
    }
}
