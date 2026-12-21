namespace RoadGuardSystem.API.Constants;

/// <summary>
/// Central machine-readable API error codes conforming to RoadGuard API platform standards.
/// Values are stable, lowercase snake_case strings intended for client error envelope parsing.
/// </summary>
public static class ApiErrorCodes
{
    public const string RegistrationOtpExpired = "registration_otp_expired";
    public const string RegistrationOtpInvalid = "registration_otp_invalid";
    public const string RegistrationIntentConsumed = "registration_intent_consumed";
    public const string RegistrationOtpAttemptsExceeded = "registration_otp_attempts_exceeded";

    public const string UploadPartUrlsExpired = "upload_part_urls_expired";
    public const string UploadSessionNotUploadable = "upload_session_not_uploadable";
    public const string UploadPartUrlsMultipartConflict = "upload_part_urls_multipart_conflict";
    public const string ValidationError = "validation_error";
    public const string UnsupportedApiVersion = "unsupported_api_version";
    public const string NotFound = "not_found";
    public const string InternalError = "internal_error";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string InvalidCredentials = "auth_invalid_credentials";
    public const string PasswordChangeRequired = "auth_password_change_required";
    public const string Unauthorized = "auth_unauthorized";
    public const string SessionRevoked = "auth_session_revoked";
    public const string RefreshTokenInvalid = "refresh_token_invalid";
    public const string RefreshTokenExpired = "refresh_token_expired";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string ConcurrencyConflict = "auth_concurrency_conflict";
    public const string DuplicateRequest = "duplicate_request";
    public const string EmailConflict = "identity_email_conflict";
    public const string AccessForbidden = "access_forbidden";
    public const string ProjectAccessForbidden = "project_access_forbidden";
    public const string ProjectNotFound = "project_not_found";
    public const string ProjectPrimaryManagerNotFound = "project_primary_pm_not_found";
    public const string ProjectHandoverFileNotFound = "project_handover_file_not_found";
    public const string ProjectCodeConflict = "project_code_conflict";
    public const string ProjectConcurrencyConflict = "concurrency_conflict";
    public const string ProjectClosed = "project_closed";
    public const string ProjectDatesInvalid = "project_dates_invalid";
    public const string RoadSectionCodeConflict = "road_section_code_conflict";
    public const string RoadSectionNotFound = "road_section_not_found";
    public const string RoadSectionConcurrencyConflict = "road_section_concurrency_conflict";
    public const string WarrantyRoadSectionNotFound = "warranty_road_section_not_found";
    public const string WarrantyHandoverDocumentNotFound = "warranty_handover_document_not_found";
    public const string WarrantySourceDocumentNotFound = "warranty_source_document_not_found";
    public const string WarrantyDatesInvalid = "warranty_dates_invalid";
    public const string IdentityUserNotFound = "identity_user_not_found";
    public const string IdentityUserInactive = "identity_user_inactive";
    public const string SurveyPlanNotFound = "survey_plan_not_found";
    public const string SurveyRequestNotFound = "survey_request_not_found";
    public const string SurveyValidationFailed = "survey_validation_failed";
    public const string SurveyInvalidStateTransition = "survey_invalid_state_transition";
    public const string NotificationNotFound = "notification_not_found";
    public const string NotificationConcurrencyConflict = "notification_concurrency_conflict";
    public const string UploadSessionNotFound = "upload_session_not_found";
    public const string FileNotFound = "file_not_found";
    public const string UploadValidationFailed = "upload_validation_failed";
    public const string UploadStorageUnavailable = "upload_storage_unavailable";
}
