/*
    mail — 004: baseline de EF Core
    Servicio: mail-services · ES-1
    Base: DataInsight de cada entorno. Ejecutar CONECTADO a esa base, después de 001–002.
    Idempotente. Marca la migración InitialCreate como ya aplicada, porque las tablas
    las crean los scripts 002 y no `dotnet ef database update`.
*/
IF OBJECT_ID(N'mail.__EFMigrationsHistory', N'U') IS NULL
BEGIN
    CREATE TABLE [mail].[__EFMigrationsHistory]
    (
        [MigrationId]    nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32)  NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM [mail].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261211205914_InitialCreate')
BEGIN
    INSERT INTO [mail].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261211205914_InitialCreate', N'10.0.15');
END
GO
