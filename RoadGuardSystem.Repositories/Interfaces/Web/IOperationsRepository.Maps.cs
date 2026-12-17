using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;

namespace RoadGuardSystem.Repositories.Web;

public partial interface IOperationsRepository
{
    Task<OperationsSlice<DefectPin>> DefectPinsAsync(OperationsScope scope, DefectPinsQuery query,
        OperationsCursor? after, CancellationToken token);
    Task<OperationsSlice<PortfolioRouteGeometry>> RouteGeometriesAsync(OperationsScope scope, RouteGeometriesQuery query,
        OperationsCursor? after, CancellationToken token);
}
