-- =============================================================================
-- DORMFIX - HỆ THỐNG QUẢN LÝ KÝ TÚC XÁ (SQL Server / Azure SQL)
-- Schema đầy đủ (26 bảng từ EF Core Migrations) + Dữ liệu danh mục phi cá nhân
-- BẢO MẬT: Không chứa thông tin tài khoản người dùng, mật khẩu hay dữ liệu cá nhân.
-- Tài khoản Quản sinh / Nhân sự đầu tiên được cấp qua biến môi trường Bootstrap:*
-- =============================================================================

﻿IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [buildings] (
        [Id] int NOT NULL IDENTITY,
        [Code] nvarchar(50) NOT NULL,
        [Name] nvarchar(50) NOT NULL,
        [Area] int NOT NULL,
        [DesignatedGender] int NOT NULL,
        [TotalRooms] int NOT NULL,
        [Capacity] int NOT NULL,
        CONSTRAINT [PK_buildings] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [equipment_categories] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(100) NOT NULL,
        [DefaultPriority] int NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        CONSTRAINT [PK_equipment_categories] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [triage_keywords] (
        [Id] int NOT NULL IDENTITY,
        [Keyword] nvarchar(100) NOT NULL,
        [TargetPriority] int NOT NULL,
        [IsNegativeMatch] bit NOT NULL DEFAULT CAST(0 AS bit),
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        CONSTRAINT [PK_triage_keywords] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [vehicles] (
        [Id] int NOT NULL IDENTITY,
        [StudentMssv] nvarchar(20) NOT NULL,
        [LicensePlate] nvarchar(30) NOT NULL,
        [VehicleType] nvarchar(50) NOT NULL,
        [RegistrationImageUrl] nvarchar(500) NULL,
        [Status] int NOT NULL,
        CONSTRAINT [PK_vehicles] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [rooms] (
        [Id] int NOT NULL IDENTITY,
        [BuildingId] int NOT NULL,
        [RoomNumber] nvarchar(50) NOT NULL,
        [Floor] int NOT NULL,
        [CurrentOccupancy] int NOT NULL DEFAULT 0,
        [QrToken] nvarchar(255) NULL,
        [Capacity] int NOT NULL DEFAULT 4,
        [ConfiguredStatus] int NULL,
        CONSTRAINT [PK_rooms] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_rooms_buildings_BuildingId] FOREIGN KEY ([BuildingId]) REFERENCES [buildings] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [parking_contracts] (
        [Id] int NOT NULL IDENTITY,
        [VehicleId] int NOT NULL,
        [StudentMssv] nvarchar(20) NOT NULL,
        [StartDate] date NOT NULL,
        [EndDate] date NOT NULL,
        [MonthlyFee] decimal(18,2) NOT NULL,
        [SePayCode] nvarchar(100) NULL,
        [Status] nvarchar(40) NOT NULL,
        CONSTRAINT [PK_parking_contracts] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_parking_contracts_vehicles_VehicleId] FOREIGN KEY ([VehicleId]) REFERENCES [vehicles] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [users] (
        [Id] int NOT NULL IDENTITY,
        [StudentCode] nvarchar(20) NOT NULL,
        [FullName] nvarchar(200) NOT NULL,
        [PasswordHash] nvarchar(500) NOT NULL,
        [Role] int NOT NULL,
        [Status] int NOT NULL,
        [MustChangePassword] bit NOT NULL DEFAULT CAST(0 AS bit),
        [SecurityStamp] nvarchar(64) NOT NULL,
        [Gender] int NULL,
        [DateOfBirth] date NULL,
        [RoomId] int NULL,
        [Phone] nvarchar(50) NULL,
        [Email] nvarchar(100) NULL,
        [Nationality] nvarchar(50) NULL,
        [Cccd] nvarchar(50) NULL,
        [Hometown] nvarchar(255) NULL,
        [Ethnicity] nvarchar(50) NULL,
        [ParentName] nvarchar(200) NULL,
        [ParentPhone] nvarchar(50) NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_users] PRIMARY KEY ([Id]),
        CONSTRAINT [AK_users_StudentCode] UNIQUE ([StudentCode]),
        CONSTRAINT [FK_users_rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [rooms] ([Id]) ON DELETE SET NULL
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [incident_reports] (
        [Id] int NOT NULL IDENTITY,
        [TicketCode] nvarchar(100) NOT NULL,
        [RoomId] int NOT NULL,
        [ReporterId] int NOT NULL,
        [CategoryId] int NOT NULL,
        [Description] nvarchar(1000) NOT NULL,
        [PreferredTimeSlot] nvarchar(100) NULL,
        [ContractorName] nvarchar(100) NULL,
        [TechnicianNote] nvarchar(500) NULL,
        [ScheduledDate] datetime2 NULL,
        [StudentFeedback] nvarchar(500) NULL,
        [FixedAt] datetime2 NULL,
        [ReviewDeadlineAt] datetime2 NULL,
        [AcceptedAt] datetime2 NULL,
        [ClosedAt] datetime2 NULL,
        [ImageSizeBytes] bigint NULL,
        [AutoPriority] int NOT NULL,
        [FinalPriority] int NOT NULL,
        [Status] int NOT NULL,
        [IsEmergency] bit NOT NULL DEFAULT CAST(0 AS bit),
        [RowVersion] varbinary(max) NOT NULL,
        [MergedIntoId] int NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        CONSTRAINT [PK_incident_reports] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_incident_reports_equipment_categories_CategoryId] FOREIGN KEY ([CategoryId]) REFERENCES [equipment_categories] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_incident_reports_incident_reports_MergedIntoId] FOREIGN KEY ([MergedIntoId]) REFERENCES [incident_reports] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_incident_reports_rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [rooms] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_incident_reports_users_ReporterId] FOREIGN KEY ([ReporterId]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [resident_import_audits] (
        [Id] uniqueidentifier NOT NULL,
        [ImportedBy] int NOT NULL,
        [ImportedAt] datetime2 NOT NULL,
        [TotalRows] int NOT NULL,
        [AcceptedRows] int NOT NULL,
        [UpdatedRows] int NOT NULL,
        [RejectedRows] int NOT NULL,
        [RejectedReasonsJson] nvarchar(max) NOT NULL,
        CONSTRAINT [PK_resident_import_audits] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_resident_import_audits_users_ImportedBy] FOREIGN KEY ([ImportedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [room_assignments] (
        [Id] uniqueidentifier NOT NULL,
        [StudentMssv] nvarchar(20) NOT NULL,
        [RoomId] int NOT NULL,
        [StartDate] date NOT NULL,
        [EndDate] date NULL,
        [Status] int NOT NULL,
        [CheckoutInspectionNote] nvarchar(1000) NULL,
        CONSTRAINT [PK_room_assignments] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_room_assignments_rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [rooms] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_room_assignments_users_StudentMssv] FOREIGN KEY ([StudentMssv]) REFERENCES [users] ([StudentCode]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [sos_alerts] (
        [Id] int NOT NULL IDENTITY,
        [StudentMssv] nvarchar(20) NOT NULL,
        [RoomId] int NULL,
        [SosType] int NOT NULL,
        [Status] int NOT NULL,
        [TriggeredAt] datetime2 NOT NULL,
        [AcknowledgedAt] datetime2 NULL,
        [DispatchedAt] datetime2 NULL,
        [DeliveredAt] datetime2 NULL,
        [AcknowledgedBy] int NULL,
        [HandledBy] nvarchar(100) NULL,
        [ResolvedAt] datetime2 NULL,
        [LastTriggeredAt] datetime2 NULL,
        [TriggerCount] int NOT NULL DEFAULT 1,
        [RequestDeduplicationKey] nvarchar(64) NULL,
        CONSTRAINT [PK_sos_alerts] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_sos_alerts_rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [rooms] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_sos_alerts_users_AcknowledgedBy] FOREIGN KEY ([AcknowledgedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_sos_alerts_users_StudentMssv] FOREIGN KEY ([StudentMssv]) REFERENCES [users] ([StudentCode]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [report_attachments] (
        [Id] int NOT NULL IDENTITY,
        [ReportId] int NOT NULL,
        [FileUrl] nvarchar(1000) NOT NULL,
        [MediaType] nvarchar(100) NOT NULL DEFAULT N'image/jpeg',
        [FileSize] bigint NOT NULL DEFAULT CAST(0 AS bigint),
        [StorageKey] nvarchar(500) NOT NULL,
        CONSTRAINT [PK_report_attachments] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_report_attachments_incident_reports_ReportId] FOREIGN KEY ([ReportId]) REFERENCES [incident_reports] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE TABLE [report_status_logs] (
        [Id] int NOT NULL IDENTITY,
        [ReportId] int NULL,
        [ActorId] int NOT NULL,
        [SosAlertId] int NULL,
        [FromStatus] int NULL,
        [ToStatus] int NULL,
        [FromPriority] int NOT NULL,
        [ToPriority] int NOT NULL,
        [Note] nvarchar(1000) NULL,
        [EventType] nvarchar(30) NOT NULL,
        [FieldName] nvarchar(50) NULL,
        [OldValue] nvarchar(1000) NULL,
        [NewValue] nvarchar(1000) NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_report_status_logs] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_report_status_logs_incident_reports_ReportId] FOREIGN KEY ([ReportId]) REFERENCES [incident_reports] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_report_status_logs_sos_alerts_SosAlertId] FOREIGN KEY ([SosAlertId]) REFERENCES [sos_alerts] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_report_status_logs_users_ActorId] FOREIGN KEY ([ActorId]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE UNIQUE INDEX [IX_buildings_Code] ON [buildings] ([Code]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE UNIQUE INDEX [IX_equipment_categories_Name] ON [equipment_categories] ([Name]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_CategoryId] ON [incident_reports] ([CategoryId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_CreatedAt] ON [incident_reports] ([CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_FinalPriority] ON [incident_reports] ([FinalPriority]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_IsEmergency] ON [incident_reports] ([IsEmergency]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_MergedIntoId] ON [incident_reports] ([MergedIntoId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_ReporterId_Status] ON [incident_reports] ([ReporterId], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_RoomId_Status] ON [incident_reports] ([RoomId], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_incident_reports_Status] ON [incident_reports] ([Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE UNIQUE INDEX [IX_incident_reports_TicketCode] ON [incident_reports] ([TicketCode]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_parking_contracts_StudentMssv_Status] ON [parking_contracts] ([StudentMssv], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_parking_contracts_VehicleId] ON [parking_contracts] ([VehicleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_report_attachments_ReportId] ON [report_attachments] ([ReportId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_report_status_logs_ActorId] ON [report_status_logs] ([ActorId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_report_status_logs_CreatedAt] ON [report_status_logs] ([CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_report_status_logs_ReportId] ON [report_status_logs] ([ReportId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_report_status_logs_SosAlertId] ON [report_status_logs] ([SosAlertId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_resident_import_audits_ImportedBy] ON [resident_import_audits] ([ImportedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_room_assignments_RoomId_Status] ON [room_assignments] ([RoomId], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_room_assignments_StudentMssv] ON [room_assignments] ([StudentMssv]) WHERE [Status] = 1');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE UNIQUE INDEX [IX_rooms_BuildingId_RoomNumber] ON [rooms] ([BuildingId], [RoomNumber]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_sos_alerts_AcknowledgedBy] ON [sos_alerts] ([AcknowledgedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_sos_alerts_RequestDeduplicationKey] ON [sos_alerts] ([RequestDeduplicationKey]) WHERE [RequestDeduplicationKey] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_sos_alerts_RoomId] ON [sos_alerts] ([RoomId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_sos_alerts_StudentMssv_Status] ON [sos_alerts] ([StudentMssv], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_triage_keywords_Keyword] ON [triage_keywords] ([Keyword]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE INDEX [IX_users_RoomId] ON [users] ([RoomId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE UNIQUE INDEX [IX_users_StudentCode] ON [users] ([StudentCode]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    CREATE UNIQUE INDEX [IX_vehicles_LicensePlate] ON [vehicles] ([LicensePlate]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118205323_InitialDormFixSchema'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261118205323_InitialDormFixSchema', N'10.0.15');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [CardChipReturnNote] nvarchar(500) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [CardChipReturned] bit NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [CardChipReturnedAt] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [CardChipReturnedBy] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [RefundAmount] decimal(18,2) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [RefundNote] nvarchar(500) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [RefundedAt] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [RefundedBy] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[incident_reports]') AND [c].[name] = N'RowVersion');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [incident_reports] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [incident_reports] ALTER COLUMN [RowVersion] varbinary(16) NOT NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    CREATE INDEX [IX_parking_contracts_CardChipReturnedBy] ON [parking_contracts] ([CardChipReturnedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    CREATE INDEX [IX_parking_contracts_RefundedBy] ON [parking_contracts] ([RefundedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD CONSTRAINT [FK_parking_contracts_users_CardChipReturnedBy] FOREIGN KEY ([CardChipReturnedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD CONSTRAINT [FK_parking_contracts_users_RefundedBy] FOREIGN KEY ([RefundedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261118212518_AddParkingCheckoutReconciliation'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261118212518_AddParkingCheckoutReconciliation', N'10.0.15');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE TABLE [payment_exceptions] (
        [Id] uniqueidentifier NOT NULL,
        [ReferenceCode] nvarchar(100) NULL,
        [SePayTransactionId] bigint NULL,
        [Gateway] nvarchar(50) NOT NULL,
        [AccountNumber] nvarchar(50) NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [Content] nvarchar(500) NOT NULL,
        [Reason] nvarchar(500) NOT NULL,
        [ReceivedAt] datetime2 NOT NULL,
        [Status] int NOT NULL,
        [AssignedRole] int NOT NULL,
        [ResolvedBy] int NULL,
        [ResolvedAt] datetime2 NULL,
        [ResolutionNote] nvarchar(500) NULL,
        CONSTRAINT [PK_payment_exceptions] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_payment_exceptions_users_ResolvedBy] FOREIGN KEY ([ResolvedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE TABLE [payment_transactions] (
        [Id] uniqueidentifier NOT NULL,
        [ReferenceCode] nvarchar(100) NOT NULL,
        [SePayTransactionId] bigint NOT NULL,
        [Gateway] nvarchar(50) NOT NULL,
        [AccountNumber] nvarchar(50) NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [Content] nvarchar(500) NOT NULL,
        [TransactionType] int NOT NULL,
        [RelatedId] uniqueidentifier NULL,
        [TransactionDateUtc] datetime2 NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_payment_transactions] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE TABLE [utility_meter_records] (
        [Id] uniqueidentifier NOT NULL,
        [RoomId] int NOT NULL,
        [PeriodMonth] int NOT NULL,
        [PeriodYear] int NOT NULL,
        [ElectricOldIndex] int NOT NULL,
        [ElectricNewIndex] int NOT NULL,
        [WaterOldIndex] int NOT NULL,
        [WaterNewIndex] int NOT NULL,
        [ElectricMeterCode] nvarchar(50) NULL,
        [WaterMeterCode] nvarchar(50) NULL,
        [RecordedBy] int NOT NULL,
        [RecordedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_utility_meter_records] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_utility_meter_records_rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [rooms] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_utility_meter_records_users_RecordedBy] FOREIGN KEY ([RecordedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE TABLE [utility_tariffs] (
        [Id] uniqueidentifier NOT NULL,
        [PricingModel] int NOT NULL,
        [TaxPolicy] int NOT NULL,
        [VatRatePercent] decimal(5,2) NOT NULL,
        [ElectricRate] decimal(18,4) NOT NULL,
        [WaterRate] decimal(18,4) NOT NULL,
        [TierScheduleJson] nvarchar(max) NULL,
        [EffectiveFrom] date NOT NULL,
        [EffectiveTo] date NULL,
        [IsApproved] bit NOT NULL,
        [ApprovalReference] nvarchar(200) NULL,
        [ApprovedBy] int NULL,
        [ApprovedAt] datetime2 NULL,
        [CreatedBy] nvarchar(100) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_utility_tariffs] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_utility_tariffs_users_ApprovedBy] FOREIGN KEY ([ApprovedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE TABLE [meter_reading_adjustments] (
        [Id] uniqueidentifier NOT NULL,
        [UtilityMeterRecordId] uniqueidentifier NOT NULL,
        [PreviousElectricNewIndex] int NULL,
        [NewElectricIndex] int NULL,
        [PreviousWaterNewIndex] int NULL,
        [NewWaterIndex] int NULL,
        [PreviousElectricMeterCode] nvarchar(50) NULL,
        [NewElectricMeterCode] nvarchar(50) NULL,
        [PreviousWaterMeterCode] nvarchar(50) NULL,
        [NewWaterMeterCode] nvarchar(50) NULL,
        [Reason] nvarchar(500) NOT NULL,
        [AdjustedBy] int NOT NULL,
        [AdjustedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_meter_reading_adjustments] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_meter_reading_adjustments_users_AdjustedBy] FOREIGN KEY ([AdjustedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_meter_reading_adjustments_utility_meter_records_UtilityMeterRecordId] FOREIGN KEY ([UtilityMeterRecordId]) REFERENCES [utility_meter_records] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE TABLE [room_utility_bills] (
        [Id] uniqueidentifier NOT NULL,
        [RoomId] int NOT NULL,
        [UtilityMeterRecordId] uniqueidentifier NOT NULL,
        [PeriodMonth] int NOT NULL,
        [PeriodYear] int NOT NULL,
        [ElectricConsumption] decimal(18,3) NOT NULL,
        [WaterConsumption] decimal(18,3) NOT NULL,
        [ElectricAmount] decimal(18,0) NOT NULL,
        [WaterAmount] decimal(18,0) NOT NULL,
        [TotalAmount] decimal(18,0) NOT NULL,
        [TariffBreakdownJson] nvarchar(max) NOT NULL,
        [SePayCode] nvarchar(50) NOT NULL,
        [Status] int NOT NULL,
        [DueDate] date NOT NULL,
        [PaidAt] datetime2 NULL,
        [PaidByStudentMssv] nvarchar(20) NULL,
        [PaidByStudentName] nvarchar(200) NULL,
        [PaymentTransactionId] uniqueidentifier NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_room_utility_bills] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_room_utility_bills_payment_transactions_PaymentTransactionId] FOREIGN KEY ([PaymentTransactionId]) REFERENCES [payment_transactions] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_room_utility_bills_rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [rooms] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_room_utility_bills_utility_meter_records_UtilityMeterRecordId] FOREIGN KEY ([UtilityMeterRecordId]) REFERENCES [utility_meter_records] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_meter_reading_adjustments_AdjustedBy] ON [meter_reading_adjustments] ([AdjustedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_meter_reading_adjustments_UtilityMeterRecordId] ON [meter_reading_adjustments] ([UtilityMeterRecordId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_payment_exceptions_AssignedRole_Status] ON [payment_exceptions] ([AssignedRole], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_payment_exceptions_ReferenceCode] ON [payment_exceptions] ([ReferenceCode]) WHERE [ReferenceCode] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_payment_exceptions_ResolvedBy] ON [payment_exceptions] ([ResolvedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_payment_exceptions_SePayTransactionId] ON [payment_exceptions] ([SePayTransactionId]) WHERE [SePayTransactionId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE UNIQUE INDEX [IX_payment_transactions_ReferenceCode] ON [payment_transactions] ([ReferenceCode]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE UNIQUE INDEX [IX_payment_transactions_SePayTransactionId] ON [payment_transactions] ([SePayTransactionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_room_utility_bills_PaymentTransactionId] ON [room_utility_bills] ([PaymentTransactionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE UNIQUE INDEX [IX_room_utility_bills_RoomId_PeriodYear_PeriodMonth] ON [room_utility_bills] ([RoomId], [PeriodYear], [PeriodMonth]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_room_utility_bills_SePayCode_Status] ON [room_utility_bills] ([SePayCode], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_room_utility_bills_UtilityMeterRecordId] ON [room_utility_bills] ([UtilityMeterRecordId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_utility_meter_records_RecordedBy] ON [utility_meter_records] ([RecordedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE UNIQUE INDEX [IX_utility_meter_records_RoomId_PeriodYear_PeriodMonth] ON [utility_meter_records] ([RoomId], [PeriodYear], [PeriodMonth]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_utility_tariffs_ApprovedBy] ON [utility_tariffs] ([ApprovedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    CREATE INDEX [IX_utility_tariffs_IsApproved_EffectiveFrom_EffectiveTo] ON [utility_tariffs] ([IsApproved], [EffectiveFrom], [EffectiveTo]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126141125_AddUtilityBillingAndSePay'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261126141125_AddUtilityBillingAndSePay', N'10.0.15');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126191500_AddRoomAmenities'
)
BEGIN
    ALTER TABLE [rooms] ADD [HasAirConditioner] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126191500_AddRoomAmenities'
)
BEGIN
    ALTER TABLE [rooms] ADD [HasWaterHeater] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126191500_AddRoomAmenities'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261126191500_AddRoomAmenities', N'10.0.15');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [ExpiryReminderFailureCount] int NOT NULL DEFAULT 0;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [ExpiryReminderLastAttemptAt] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [ExpiryReminderLastError] nvarchar(500) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [ExpiryReminderSentAt] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    ALTER TABLE [parking_contracts] ADD [ExpiryReminderSentForEndDate] date NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE TABLE [parking_refunds] (
        [Id] uniqueidentifier NOT NULL,
        [ParkingContractId] int NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [CardReturnedAt] datetime2 NOT NULL,
        [RefundedAt] datetime2 NOT NULL,
        [RefundedBy] int NOT NULL,
        [CardReturnNote] nvarchar(500) NULL,
        [RefundNote] nvarchar(500) NULL,
        CONSTRAINT [PK_parking_refunds] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_parking_refunds_parking_contracts_ParkingContractId] FOREIGN KEY ([ParkingContractId]) REFERENCES [parking_contracts] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_parking_refunds_users_RefundedBy] FOREIGN KEY ([RefundedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE TABLE [parking_renewal_policies] (
        [Id] uniqueidentifier NOT NULL,
        [MaxRenewalMonths] int NOT NULL,
        [MonthEndRule] int NOT NULL,
        [DefaultMonthlyFee] decimal(18,2) NOT NULL,
        [IsApproved] bit NOT NULL,
        [ApprovalReference] nvarchar(200) NULL,
        [ApprovedBy] int NULL,
        [ApprovedAt] datetime2 NULL,
        [UpdatedBy] nvarchar(100) NOT NULL,
        [UpdatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_parking_renewal_policies] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_parking_renewal_policies_users_ApprovedBy] FOREIGN KEY ([ApprovedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE TABLE [parking_renewal_requests] (
        [Id] uniqueidentifier NOT NULL,
        [ParkingContractId] int NOT NULL,
        [Months] int NOT NULL,
        [ExpectedAmount] decimal(18,2) NOT NULL,
        [SePayCode] nvarchar(100) NOT NULL,
        [Status] int NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [PaidAt] datetime2 NULL,
        [PaymentTransactionId] uniqueidentifier NULL,
        [PreviousEndDate] date NULL,
        [NewEndDate] date NULL,
        CONSTRAINT [PK_parking_renewal_requests] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_parking_renewal_requests_parking_contracts_ParkingContractId] FOREIGN KEY ([ParkingContractId]) REFERENCES [parking_contracts] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_parking_renewal_requests_payment_transactions_PaymentTransactionId] FOREIGN KEY ([PaymentTransactionId]) REFERENCES [payment_transactions] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE TABLE [vehicle_change_requests] (
        [Id] uniqueidentifier NOT NULL,
        [VehicleId] int NOT NULL,
        [StudentMssv] nvarchar(20) NOT NULL,
        [RequestType] int NOT NULL,
        [PreviousLicensePlate] nvarchar(20) NULL,
        [ProposedLicensePlate] nvarchar(20) NOT NULL,
        [ProposedVehicleType] nvarchar(50) NULL,
        [RegistrationImageUrl] nvarchar(500) NOT NULL,
        [StorageKey] nvarchar(500) NULL,
        [MediaType] nvarchar(100) NULL,
        [Status] int NOT NULL,
        [SubmittedAt] datetime2 NOT NULL,
        [ReviewedBy] int NULL,
        [ReviewedAt] datetime2 NULL,
        [ReviewNote] nvarchar(500) NULL,
        CONSTRAINT [PK_vehicle_change_requests] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_vehicle_change_requests_users_ReviewedBy] FOREIGN KEY ([ReviewedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_vehicle_change_requests_vehicles_VehicleId] FOREIGN KEY ([VehicleId]) REFERENCES [vehicles] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_contracts_Status_EndDate] ON [parking_contracts] ([Status], [EndDate]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_refunds_ParkingContractId] ON [parking_refunds] ([ParkingContractId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_refunds_RefundedBy] ON [parking_refunds] ([RefundedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_renewal_policies_ApprovedBy] ON [parking_renewal_policies] ([ApprovedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_renewal_policies_IsApproved_UpdatedAt] ON [parking_renewal_policies] ([IsApproved], [UpdatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_renewal_requests_ParkingContractId_Status] ON [parking_renewal_requests] ([ParkingContractId], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_renewal_requests_PaymentTransactionId] ON [parking_renewal_requests] ([PaymentTransactionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_parking_renewal_requests_SePayCode_Status] ON [parking_renewal_requests] ([SePayCode], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_vehicle_change_requests_ReviewedBy] ON [vehicle_change_requests] ([ReviewedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_vehicle_change_requests_Status_SubmittedAt] ON [vehicle_change_requests] ([Status], [SubmittedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_vehicle_change_requests_StudentMssv] ON [vehicle_change_requests] ([StudentMssv]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    CREATE INDEX [IX_vehicle_change_requests_VehicleId_Status] ON [vehicle_change_requests] ([VehicleId], [Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126214905_AddMpsParkingWorkflows'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261126214905_AddMpsParkingWorkflows', N'10.0.15');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE TABLE [operational_notices] (
        [Id] uniqueidentifier NOT NULL,
        [Title] nvarchar(200) NOT NULL,
        [Content] nvarchar(max) NOT NULL,
        [Priority] int NOT NULL,
        [TargetScope] int NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedBy] int NOT NULL,
        [Category] nvarchar(30) NOT NULL,
        [ExpectedEndAt] datetime2 NULL,
        [WaterRestoredAt] datetime2 NULL,
        [EditedAt] datetime2 NULL,
        [Version] int NOT NULL DEFAULT 1,
        CONSTRAINT [PK_operational_notices] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_operational_notices_target_scope] CHECK ([TargetScope] IN (1, 2, 3)),
        CONSTRAINT [FK_operational_notices_users_CreatedBy] FOREIGN KEY ([CreatedBy]) REFERENCES [users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE TABLE [notice_targets] (
        [Id] int NOT NULL IDENTITY,
        [OperationalNoticeId] uniqueidentifier NOT NULL,
        [BuildingId] int NULL,
        [RoomId] int NULL,
        CONSTRAINT [PK_notice_targets] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_notice_targets_exclusive_target] CHECK (([BuildingId] IS NOT NULL AND [RoomId] IS NULL) OR ([BuildingId] IS NULL AND [RoomId] IS NOT NULL)),
        CONSTRAINT [FK_notice_targets_buildings_BuildingId] FOREIGN KEY ([BuildingId]) REFERENCES [buildings] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_notice_targets_operational_notices_OperationalNoticeId] FOREIGN KEY ([OperationalNoticeId]) REFERENCES [operational_notices] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_notice_targets_rooms_RoomId] FOREIGN KEY ([RoomId]) REFERENCES [rooms] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE TABLE [notice_translations] (
        [Id] uniqueidentifier NOT NULL,
        [OperationalNoticeId] uniqueidentifier NOT NULL,
        [NoticeVersion] int NOT NULL,
        [Language] nvarchar(5) NOT NULL,
        [TranslatedTitle] nvarchar(200) NOT NULL,
        [TranslatedContent] nvarchar(max) NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_notice_translations] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_notice_translations_operational_notices_OperationalNoticeId] FOREIGN KEY ([OperationalNoticeId]) REFERENCES [operational_notices] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE INDEX [IX_notice_targets_BuildingId] ON [notice_targets] ([BuildingId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_notice_targets_OperationalNoticeId_BuildingId] ON [notice_targets] ([OperationalNoticeId], [BuildingId]) WHERE [BuildingId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_notice_targets_OperationalNoticeId_RoomId] ON [notice_targets] ([OperationalNoticeId], [RoomId]) WHERE [RoomId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE INDEX [IX_notice_targets_RoomId] ON [notice_targets] ([RoomId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE UNIQUE INDEX [IX_notice_translations_OperationalNoticeId_NoticeVersion_Language] ON [notice_translations] ([OperationalNoticeId], [NoticeVersion], [Language]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE INDEX [IX_operational_notices_Category_IsActive_ExpectedEndAt] ON [operational_notices] ([Category], [IsActive], [ExpectedEndAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE INDEX [IX_operational_notices_CreatedBy] ON [operational_notices] ([CreatedBy]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    CREATE INDEX [IX_operational_notices_IsActive_Priority_CreatedAt] ON [operational_notices] ([IsActive], [Priority], [CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126222306_AddOperationalNotices'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261126222306_AddOperationalNotices', N'10.0.15');
END;

COMMIT;
GO

-- =============================================================================
-- DỮ LIỆU DANH MỤC PHI CÁ NHÂN (Buildings A1-A11, Rooms, Categories, Keywords)
-- =============================================================================
BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A1') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A1', N'Tòa A1', 1, 1, 18, 122);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A2') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A2', N'Tòa A2', 1, 1, 18, 111);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A3') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A3', N'Tòa A3', 1, 1, 14, 85);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A4') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A4', N'Tòa A4', 1, 1, 15, 96);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A5') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A5', N'Tòa A5', 1, 1, 13, 84);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A6') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A6', N'Tòa A6', 1, 1, 15, 98);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A7') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A7', N'Tòa A7', 2, 1, 18, 95);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A8') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A8', N'Tòa A8', 2, 1, 13, 79);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A9') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A9', N'Tòa A9', 2, 1, 18, 105);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A10') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A10', N'Tòa A10', 2, 1, 18, 111);
IF NOT EXISTS (SELECT 1 FROM [buildings] WHERE [Code] = N'A11') INSERT INTO [buildings] ([Code], [Name], [Area], [DesignatedGender], [TotalRooms], [Capacity]) VALUES (N'A11', N'Tòa A11', 2, 1, 18, 105);

IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P1') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P1', 1, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P2') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P2', 1, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P3') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P3', 1, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P4') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P4', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P5') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P5', 1, 0, NULL, 2, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P6') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P6', 1, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P7') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P7', 2, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P8') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P8', 2, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P9') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P9', 2, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P10') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P10', 2, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P11') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P11', 2, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P12') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P12', 2, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P13') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P13', 3, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P14') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P14', 3, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P15') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P15', 3, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P16') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P16', 3, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P17') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P17', 3, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A1' AND r.[RoomNumber] = N'P18') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P18', 3, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A1';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P19') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P19', 1, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P20') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P20', 1, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P21') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P21', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P22') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P22', 1, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P23') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P23', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P24') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P24', 1, 0, NULL, 6, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P25') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P25', 2, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P26') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P26', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P27') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P27', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P28') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P28', 2, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P29') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P29', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P30') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P30', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P31') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P31', 3, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P32') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P32', 3, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P33') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P33', 3, 0, NULL, 4, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P34') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P34', 3, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P35') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P35', 3, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A2' AND r.[RoomNumber] = N'P36') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P36', 3, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A2';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'TH TO') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH TO', 0, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'TH BE') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH BE', 0, 0, NULL, 3, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P37') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P37', 1, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P38') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P38', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P39') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P39', 1, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P40') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P40', 1, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P41') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P41', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P42') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P42', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P43') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P43', 2, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P44') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P44', 2, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P45') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P45', 2, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P46') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P46', 2, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P47') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P47', 2, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A3' AND r.[RoomNumber] = N'P48') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P48', 2, 0, NULL, 6, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A3';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'TH1A4') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH1A4', 0, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'TH2A4') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH2A4', 0, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'TH BE') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH BE', 0, 0, NULL, 3, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P49') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P49', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P50') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P50', 1, 0, NULL, 8, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P51') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P51', 1, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P52') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P52', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P53') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P53', 1, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P54') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P54', 1, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P55') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P55', 2, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P56') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P56', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P57') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P57', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P58') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P58', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P59') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P59', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A4' AND r.[RoomNumber] = N'P60') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P60', 2, 0, NULL, 4, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A4';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'THA5') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'THA5', 0, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P61') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P61', 1, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P62') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P62', 1, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P63') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P63', 1, 0, NULL, 6, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P64') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P64', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P65') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P65', 1, 0, NULL, 8, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P66') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P66', 1, 0, NULL, 6, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P67') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P67', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P68') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P68', 2, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P69') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P69', 2, 0, NULL, 8, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P70') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P70', 2, 0, NULL, 6, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P71') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P71', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A5' AND r.[RoomNumber] = N'P72') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P72', 2, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A5';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'TH1A6') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH1A6', 0, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'TH2') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH2', 0, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'TH BE') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH BE', 0, 0, NULL, 4, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P73') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P73', 1, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P74') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P74', 1, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P75') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P75', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P76') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P76', 1, 0, NULL, 6, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P77') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P77', 1, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P78') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P78', 1, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P79') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P79', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P80') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P80', 2, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P81') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P81', 2, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P82') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P82', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P83') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P83', 2, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A6' AND r.[RoomNumber] = N'P84') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P84', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A6';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'TH') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'TH', 0, 0, NULL, 4, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P85') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P85', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P86') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P86', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P87') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P87', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P90') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P90', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P91') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P91', 1, 0, NULL, 4, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P92') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P92', 1, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P93') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P93', 2, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P98') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P98', 2, 0, NULL, 3, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P99') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P99', 2, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P102') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P102', 2, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P104') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P104', 2, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P105') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P105', 2, 0, NULL, 5, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P109') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P109', 3, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P110') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P110', 3, 0, NULL, 4, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P112') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P112', 3, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P113') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P113', 3, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A7' AND r.[RoomNumber] = N'P114') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P114', 3, 0, NULL, 6, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A7';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P150') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P150', 1, 0, NULL, 4, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P151') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P151', 1, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P152') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P152', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P153') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P153', 1, 0, NULL, 6, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P154') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P154', 1, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P155') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P155', 1, 0, NULL, 7, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P156') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P156', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P157') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P157', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P158') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P158', 2, 0, NULL, 7, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P159') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P159', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P160') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P160', 2, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P161') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P161', 2, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A8' AND r.[RoomNumber] = N'P162') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P162', 3, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A8';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P163') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P163', 1, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P164') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P164', 1, 0, NULL, 8, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P165') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P165', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P166') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P166', 1, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P167') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P167', 1, 0, NULL, 4, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P168') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P168', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P169') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P169', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P170') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P170', 2, 0, NULL, 6, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P171') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P171', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P172') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P172', 2, 0, NULL, 4, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P173') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P173', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P174') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P174', 2, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P175') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P175', 3, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P176') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P176', 3, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P177') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P177', 3, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P178') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P178', 3, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P179') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P179', 3, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A9' AND r.[RoomNumber] = N'P180') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P180', 3, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A9';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P181') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P181', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P182') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P182', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P183') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P183', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P184') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P184', 1, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P185') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P185', 1, 0, NULL, 7, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P186') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P186', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P187') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P187', 2, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P188') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P188', 2, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P189') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P189', 2, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P190') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P190', 2, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P191') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P191', 2, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P192') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P192', 2, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P193') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P193', 3, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P194') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P194', 3, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P195') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P195', 3, 0, NULL, 7, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P196') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P196', 3, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P197') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P197', 3, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A10' AND r.[RoomNumber] = N'P198') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P198', 3, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A10';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P199') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P199', 1, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P200') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P200', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P201') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P201', 1, 0, NULL, 6, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P202') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P202', 1, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P203') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P203', 1, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P204') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P204', 1, 0, NULL, 6, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P205') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P205', 2, 0, NULL, 6, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P206') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P206', 2, 0, NULL, 6, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P207') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P207', 2, 0, NULL, 4, NULL, 0, 1 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P208') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P208', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P209') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P209', 2, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P210') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P210', 2, 0, NULL, 8, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P211') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P211', 3, 0, NULL, 5, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P212') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P212', 3, 0, NULL, 5, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P213') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P213', 3, 0, NULL, 7, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P214') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P214', 3, 0, NULL, 6, NULL, 1, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P215') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P215', 3, 0, NULL, 5, NULL, 0, 0 FROM [buildings] WHERE [Code] = N'A11';
IF NOT EXISTS (SELECT 1 FROM [rooms] r INNER JOIN [buildings] b ON b.[Id] = r.[BuildingId] WHERE b.[Code] = N'A11' AND r.[RoomNumber] = N'P216') INSERT INTO [rooms] ([BuildingId], [RoomNumber], [Floor], [CurrentOccupancy], [QrToken], [Capacity], [ConfiguredStatus], [HasAirConditioner], [HasWaterHeater]) SELECT [Id], N'P216', 3, 0, NULL, 6, NULL, 1, 1 FROM [buildings] WHERE [Code] = N'A11';

IF NOT EXISTS (SELECT 1 FROM [equipment_categories] WHERE [Name] = N'Điện') INSERT INTO [equipment_categories] ([Name], [DefaultPriority], [IsActive]) VALUES (N'Điện', 2, 1);
IF NOT EXISTS (SELECT 1 FROM [equipment_categories] WHERE [Name] = N'Nước') INSERT INTO [equipment_categories] ([Name], [DefaultPriority], [IsActive]) VALUES (N'Nước', 2, 1);
IF NOT EXISTS (SELECT 1 FROM [equipment_categories] WHERE [Name] = N'Mộc/Cửa') INSERT INTO [equipment_categories] ([Name], [DefaultPriority], [IsActive]) VALUES (N'Mộc/Cửa', 3, 1);
IF NOT EXISTS (SELECT 1 FROM [equipment_categories] WHERE [Name] = N'Khác') INSERT INTO [equipment_categories] ([Name], [DefaultPriority], [IsActive]) VALUES (N'Khác', 3, 1);

IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'chập điện') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'chập điện', 1, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'cháy') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'cháy', 1, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'khói độc') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'khói độc', 1, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'kẹt thang') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'kẹt thang', 1, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'rò điện') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'rò điện', 1, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'bốc khói') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'bốc khói', 1, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'mất nước') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'mất nước', 2, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'rò rỉ') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'rò rỉ', 2, 0, 1);
IF NOT EXISTS (SELECT 1 FROM [triage_keywords] WHERE [Keyword] = N'mất điện') INSERT INTO [triage_keywords] ([Keyword], [TargetPriority], [IsNegativeMatch], [IsActive]) VALUES (N'mất điện', 2, 0, 1);

COMMIT;
GO
