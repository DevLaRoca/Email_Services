/*
    mail — 005: índice por StartedAt en EmailAttempt
    Servicio: mail-services · ES-18
    Base: DataInsight de cada entorno. Ejecutar CONECTADO a esa base, después de 001–004.
    Idempotente. Crea IX_EmailAttempt_StartedAt (conteo de la ventana de 60 s del límite global de envío)
    y marca la migración EmailAttemptStartedAtIndex como ya aplicada.
*/
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EmailAttempt_StartedAt' AND object_id = OBJECT_ID(N'[mail].[EmailAttempt]'))
BEGIN
    CREATE INDEX [IX_EmailAttempt_StartedAt] ON [mail].[EmailAttempt] ([StartedAt]);
END
GO

IF NOT EXISTS (SELECT 1 FROM [mail].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261215175618_EmailAttemptStartedAtIndex')
BEGIN
    INSERT INTO [mail].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261215175618_EmailAttemptStartedAtIndex', N'10.0.15');
END
GO
