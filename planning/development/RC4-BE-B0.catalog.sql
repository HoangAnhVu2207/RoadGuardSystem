-- Canonical RC4 catalog for a newly provisioned database.
SET NOCOUNT ON;

IF EXISTS (SELECT 1 FROM dbo.DefectTypes)
    THROW 51240, 'RC4 catalog bootstrap expects an empty catalog.', 1;

INSERT INTO dbo.DefectTypes (Code, Name, IsActive)
VALUES ('ALLIGATOR_CRACK', N'Alligator crack', 1),
       ('LONGITUDINAL_CRACK', N'Longitudinal crack', 1),
       ('OBLIQUE_CRACK', N'Oblique crack', 1),
       ('POTHOLE', N'Pothole', 1),
       ('REPAIR_PATCH', N'Repair patch', 1),
       ('TRANSVERSE_CRACK', N'Transverse crack', 1);
