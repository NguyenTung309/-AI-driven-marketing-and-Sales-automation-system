-- Trang thai ket noi page <-> nen tang, cap nhat tu webhook connect_status cua Pancake.
-- One SqlCommand, no GO. Safe to re-run.

IF OBJECT_ID(N'dbo.inboxes', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.inboxes', N'connection_status') IS NULL
        ALTER TABLE dbo.inboxes ADD connection_status NVARCHAR(16) NULL;
    IF COL_LENGTH(N'dbo.inboxes', N'connection_status_at') IS NULL
        ALTER TABLE dbo.inboxes ADD connection_status_at DATETIMEOFFSET NULL;
END
