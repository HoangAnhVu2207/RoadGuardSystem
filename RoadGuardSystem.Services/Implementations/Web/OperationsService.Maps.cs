using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Services.Web;

public sealed partial class OperationsService
{
    public Task<OperationsPage<DefectPin>> DefectPinsAsync(Guid actor, UserRoleCode role,
        DefectPinsQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        query.Status = Code(query.Status, "VERIFIED", "RESOLVED", "CLOSED");
        query.ProjectIds = ProjectIds(query.ProjectIds);
        return PageAsync(actor, role, query.ProjectIds, query, codec, repository.DefectPinsAsync, token);
    }

    public Task<OperationsPage<PortfolioRouteGeometry>> RouteGeometriesAsync(Guid actor, UserRoleCode role,
        RouteGeometriesQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        query.ProjectIds = ProjectIds(query.ProjectIds);
        query.RouteIds = ProjectIds(query.RouteIds);
        return PageAsync(actor, role, query.ProjectIds, query, codec, repository.RouteGeometriesAsync, token);
    }
}
