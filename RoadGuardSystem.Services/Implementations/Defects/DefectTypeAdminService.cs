using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.Repositories.Defects;

namespace RoadGuardSystem.Services.Implementations.Defects;

public sealed record DefectTypeAdminResponse(int Status, string? Code = null,
    DefectTypeAdminDto[]? Items = null);

public sealed class DefectTypeAdminService(IDefectTypeAdminRepository repository)
{
    public async Task<DefectTypeAdminResponse> ListAsync(Guid actor, UserRoleCode role, CancellationToken token)
        => role == UserRoleCode.Supervisor ? Map(await repository.ListAsync(actor, token)) : new(403, "access_forbidden");

    private static DefectTypeAdminResponse Map(DefectTypeAdminResult result)
        => new(result.Status, result.Code, result.Items?.Select(ToDto).ToArray());

    private static DefectTypeAdminDto ToDto(DefectTypeAdminFact row)
        => new(row.Code, row.Name, row.Description, row.IsActive, row.Version);
}