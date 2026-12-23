/*
    mail — 007: adjuntos solo en File Service
    Servicio: mail-services · ES-20
    Base: DataInsight de cada entorno. Ejecutar CONECTADO a esa base, después de 001–006. Ejecutar ANTES de desplegar 1.3.0.
    Idempotente. Qué borra: pasa a 'Cancelled' los correos 'Queued' o 'Sending' que tengan un adjunto 'disk', borra
    todas las filas de EmailAttachment con StorageKind 'disk' (los archivos de la carpeta attachments no se tocan:
    se borran a mano) y recrea el check con ('fileservice'). Marca la migración FileServiceOnlyAttachments como ya aplicada.
*/
SET XACT_ABORT ON;
GO

-- En una transacción: si algo falla a la mitad no queda el check borrado. La guarda de idempotencia es la definición
-- actual del check: mientras todavía menciona 'disk', falta aplicar el cambio.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_EmailAttachment_StorageKind' AND parent_object_id = OBJECT_ID(N'[mail].[EmailAttachment]') AND definition LIKE N'%disk%')
BEGIN
    BEGIN TRANSACTION;

    UPDATE [mail].[EmailMessage] SET [Status] = 'Cancelled'
    WHERE [Status] IN ('Queued','Sending')
      AND EXISTS (SELECT 1 FROM [mail].[EmailAttachment] a WHERE a.[EmailId] = [EmailMessage].[EmailId] AND a.[StorageKind] = 'disk');

    DELETE FROM [mail].[EmailAttachment] WHERE [StorageKind] = 'disk';

    ALTER TABLE [mail].[EmailAttachment] DROP CONSTRAINT [CK_EmailAttachment_StorageKind];
    ALTER TABLE [mail].[EmailAttachment] ADD CONSTRAINT [CK_EmailAttachment_StorageKind] CHECK ([StorageKind] IN ('fileservice'));

    COMMIT TRANSACTION;
END
GO

IF NOT EXISTS (SELECT 1 FROM [mail].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261222172705_FileServiceOnlyAttachments')
BEGIN
    INSERT INTO [mail].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261222172705_FileServiceOnlyAttachments', N'10.0.15');
END
GO
