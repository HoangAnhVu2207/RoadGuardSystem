namespace RoadGuardSystem.BusinessObjects.Messaging;

// Generic text contains no protected source payload and is shared by first delivery and retry.
public static class NotificationMessageContent
{
    public static (string Title, string Body) For(NotificationEventKind kind) => kind switch
    {
        NotificationEventKind.SurveyAssessed => ("Dataset assessment recorded", "An assessment is available for your survey dataset. Open the protected assessment; this does not complete the task."),
        NotificationEventKind.SurveyAssigned or NotificationEventKind.FieldAssigned or NotificationEventKind.RepairAssigned => ("Task assigned", "A task has been assigned. Open the protected task to review its current scope."),
        NotificationEventKind.FieldAssignmentEnded => ("Task reassigned", "Your measurement task was reassigned. Your assignment has ended."),
        NotificationEventKind.SurveySubmitted or NotificationEventKind.FieldSubmitted or NotificationEventKind.RepairSubmitted => ("Submission awaiting review", "A task submission is awaiting project manager review."),
        NotificationEventKind.FieldObservationReviewed => ("Nguồn hiện trường có quyết định mới", "PM đã xem xét hoặc điều chỉnh liên kết nguồn hiện trường; mở hồ sơ để xem chi tiết."),
        NotificationEventKind.FieldObservationSubmitted => ("Lỗi phát sinh cần xem xét", "Crew đã gửi một ghi nhận hiện trường cần PM xem xét."),
        NotificationEventKind.FieldPointSubmitted => ("Kết quả điểm sửa chờ hậu kiểm", "Crew đã nộp kết quả điểm sửa; PM cần kiểm chứng trước khi xác nhận."),
        NotificationEventKind.FieldPointSupplementRequested => ("Điểm sửa cần bổ sung", "PM yêu cầu bổ sung hồ sơ của một điểm sửa. Không gia hạn quyền thi công."),
        NotificationEventKind.FieldPointStopped => ("Point stop order recorded", "PM stopped this execution. Preserve all performed-work facts; do not resume under the old start."),
        NotificationEventKind.FieldPointIncident => ("Point work stopped", "Crew recorded an incident. PM must review; the point is not complete."),
        NotificationEventKind.FieldPointResultRejected => ("Point result not accepted", "PM rejected this result. Open its protected history; no new execution is authorized."),
        NotificationEventKind.FieldPointDisposition => ("Point disposition recorded", "PM recorded a non-success disposition. Any NORMAL continuation requires its own approval and assignment."),
        NotificationEventKind.FieldPointConfirmed => ("Điểm FastTrack đã được xác nhận", "PM đã xác nhận kết quả điểm FastTrack. Đây là thông báo, không yêu cầu SUP duyệt lại."),
        NotificationEventKind.SurveySupplementRequested or NotificationEventKind.FieldSupplementRequested or NotificationEventKind.RepairReworkRequested => ("Supplement or rework requested", "A task requires additional evidence or rework. Open the protected task for details."),
        NotificationEventKind.SupervisorApprovalRequired => ("Supervisor review required", "A current project responsibility requires Supervisor review."),
        NotificationEventKind.FastTrackConfirmedInformation => ("Fast-track confirmation recorded", "The project manager has confirmed fast-track work. This information does not request normal-mode approval."),
        NotificationEventKind.DeadlineBreached => ("Deadline overdue", "A business deadline has passed. This notification does not approve or close any work."),
        NotificationEventKind.SafetyMeasureAssigned => ("Temporary safety assigned", "A temporary safety responsibility was assigned under an approved repair plan."),
        NotificationEventKind.SafetyWarning or NotificationEventKind.SafetyInspectionDue => ("Safety responsibility requires attention", "A safety responsibility requires attention. Reading this notification does not acknowledge the danger."),
        NotificationEventKind.WeeklyReviewPending => ("Weekly pending review", "Review responsibilities remain pending for this calendar occurrence."),
        NotificationEventKind.ProjectObligationTransferred or NotificationEventKind.ProjectHandlingRenewed => ("Project responsibility updated", "A protected project responsibility has a recorded update."),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
