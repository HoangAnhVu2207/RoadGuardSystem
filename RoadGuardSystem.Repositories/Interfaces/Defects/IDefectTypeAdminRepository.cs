namespace RoadGuardSystem.Repositories.Defects;

public sealed record DefectTypeAdminFact(string Code, string Name, string? Description, bool IsActive, string Version);
public sealed record DefectTypeAdminResult(int Status, string? Code = null,
    DefectTypeAdminFact[]? Items = null);

public interface IDefectTypeAdminRepository
{
    Task<DefectTypeAdminResult> ListAsync(Guid actor, CancellationToken token);
}