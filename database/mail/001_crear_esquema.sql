/*
    mail — 001: esquema del servicio mail-services
    Base: la base DataInsight de cada entorno (pruebas: Test_DataInsight). ADR 0005.
    Ejecutar CONECTADO a la base destino, p. ej.:
        sqlcmd -S <servidor> -d Test_DataInsight -i 001_crear_esquema.sql
    Idempotente: se puede ejecutar más de una vez. No crea bases ni cambia opciones de la base.
*/
IF SCHEMA_ID(N'mail') IS NULL
    EXEC (N'CREATE SCHEMA [mail] AUTHORIZATION [dbo];');
GO
