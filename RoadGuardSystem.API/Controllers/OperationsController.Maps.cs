using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class OperationsController
{
    [HttpGet("~/api/v{version:apiVersion}/projects/operations/defect-pins", Name = "ListPortfolioDefectPins")]
    [ProducesResponseType<OperationsPage<DefectPin>>(200)]
    public Task<IActionResult> DefectPins([FromQuery] DefectPinsQuery query, CancellationToken token) =>
        Run((actor, role) => operations.DefectPinsAsync(actor, role, query, Codec(), token));

    [HttpGet("~/api/v{version:apiVersion}/projects/operations/route-geometries", Name = "ListPortfolioRouteGeometries")]
    [ProducesResponseType<OperationsPage<PortfolioRouteGeometry>>(200)]
    public Task<IActionResult> RouteGeometries([FromQuery] RouteGeometriesQuery query, CancellationToken token) =>
        Run((actor, role) => operations.RouteGeometriesAsync(actor, role, query, Codec(), token));
}
