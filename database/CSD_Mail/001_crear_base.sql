/*
    CSD_Mail — 001: base de datos y esquema
    Servicio: csd-mail · ADR 0005 (base propia CSD_Mail, esquema mail)
    Idempotente: se puede ejecutar más de una vez.
    Ejecutar con un usuario con permiso CREATE DATABASE.
*/
USE [master];
GO

IF DB_ID(N'CSD_Mail') IS NULL
BEGIN
    -- Archivos en las rutas por defecto de la instancia. Si el servidor usa rutas propias, agregar
    -- ON PRIMARY (NAME = ..., FILENAME = ...) LOG ON (...).
    CREATE DATABASE [CSD_Mail];
END
GO

ALTER DATABASE [CSD_Mail] SET RECOVERY FULL;
-- Lecturas sin bloquear a los escritores (búsquedas y GET mientras el worker actualiza estados).
ALTER DATABASE [CSD_Mail] SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;
GO

USE [CSD_Mail];
GO

IF SCHEMA_ID(N'mail') IS NULL
    EXEC (N'CREATE SCHEMA [mail] AUTHORIZATION [dbo];');
GO
