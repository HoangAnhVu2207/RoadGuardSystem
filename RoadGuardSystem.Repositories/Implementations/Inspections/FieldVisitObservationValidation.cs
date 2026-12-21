using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

/// <summary>The same observation shape rule is used by online intake and signed evidence admission.</summary>
internal static class FieldVisitObservationValidation
{
    public static bool Validate(FieldInspectionTask task, string captureType, int measurementCount,
        bool? repaired, string? unrepairedReason, FieldVisitObservationFact? visit)
    {
        if (visit is null) return false;
        if (task.TaskMode != "MEASURE_ONLY" || task.Purpose is not (FieldInspectionPurpose.Verification or FieldInspectionPurpose.PreMeasurement) ||
            captureType != "MEASUREMENT" || measurementCount != 0 || repaired is not null || unrepairedReason is not null ||
            visit.Outcome is not ("DEFECT_NOT_OBSERVED" or "SITE_INACCESSIBLE") || visit.OccurredAt == default ||
            string.IsNullOrWhiteSpace(visit.Detail) || visit.Detail.Length > 1000 || visit.InspectedArea?.Length > 500 ||
            (visit.Outcome == "DEFECT_NOT_OBSERVED" && string.IsNullOrWhiteSpace(visit.InspectedArea)) ||
            (visit.Outcome == "SITE_INACCESSIBLE" && visit.InspectedArea is not null))
            throw new ArgumentException("Invalid field visit observation.");
        return true;
    }
}
