/*
    mail — 006: adjuntos por referencia a File Service
    Servicio: mail-services · ES-19
    Base: DataInsight de cada entorno. Ejecutar CONECTADO a esa base, después de 001–005.
    Idempotente. Borra las filas de adjuntos 'report' (de prueba del stub), amplía StorageKind a varchar(20),
    agrega Sha256 y ExpiresAt, recrea el check con ('disk', 'fileservice') y marca la migración
    FileServiceAttachments como ya aplicada.
*/
SET XACT_ABORT ON;
GO

-- En una transacción: si algo falla a la mitad no queda el check borrado sin las columnas nuevas (la guarda de
-- idempotencia es la columna Sha256).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'[mail].[EmailAttachment]') AND name = N'Sha256')
BEGIN
    BEGIN TRANSACTION;

    DELETE FROM [mail].[EmailAttachment] WHERE [StorageKind] = 'report';

    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_EmailAttachment_StorageKind' AND parent_object_id = OBJECT_ID(N'[mail].[EmailAttachment]'))
    BEGIN
        ALTER TABLE [mail].[EmailAttachment] DROP CONSTRAINT [CK_EmailAttachment_StorageKind];
    END

    ALTER TABLE [mail].[EmailAttachment] ALTER COLUMN [StorageKind] varchar(20) NOT NULL;
    ALTER TABLE [mail].[EmailAttachment] ADD [Sha256] char(64) NULL;
    ALTER TABLE [mail].[EmailAttachment] ADD [ExpiresAt] datetime2(3) NULL;
    ALTER TABLE [mail].[EmailAttachment] ADD CONSTRAINT [CK_EmailAttachment_StorageKind] CHECK ([StorageKind] IN ('disk', 'fileservice'));

    COMMIT TRANSACTION;
END
GO

IF NOT EXISTS (SELECT 1 FROM [mail].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261221184253_FileServiceAttachments')
BEGIN
    INSERT INTO [mail].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261221184253_FileServiceAttachments', N'10.0.15');
END
GO
