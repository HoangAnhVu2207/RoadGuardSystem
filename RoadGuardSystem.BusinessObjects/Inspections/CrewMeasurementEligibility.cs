using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;

namespace RoadGuardSystem.BusinessObjects.Inspections;

public static class CrewMeasurementEligibility
{
    public static string? DefectStateReason(DefectStatus status) => status switch
    {
        DefectStatus.Verified => null,
        DefectStatus.Resolved => "defect_resolved",
        DefectStatus.Closed => "defect_closed",
        _ => "not_verified"
    };

    public static string? BlockReason(DefectStatus status, bool sectionCurrent, bool sectionExpired,
        string code, bool activeCode, bool validPoint, bool pendingReview) =>
        DefectStateReason(status) ??
        (!sectionCurrent ? "section_changed" :
         sectionExpired ? "section_expired" :
         !activeCode || !FixedDefectCatalog.Contains(code) || code == "REPAIR_PATCH" ? "type_not_measurable" :
         !validPoint ? "invalid_point" :
         pendingReview ? "measurement_pending_review" : null);
}
