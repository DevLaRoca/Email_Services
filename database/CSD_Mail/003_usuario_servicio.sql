/*
    CSD_Mail — 003: usuario de la cuenta del servicio de Windows
    Reemplazar [DOMINIO\svc-csd-mail] por la cuenta real con la que corre csd-mail en cada servidor.
    El servicio solo lee y escribe datos del esquema mail; no crea ni altera tablas.
*/
USE [master];
GO

IF SUSER_ID(N'DOMINIO\svc-csd-mail') IS NULL
    CREATE LOGIN [DOMINIO\svc-csd-mail] FROM WINDOWS WITH DEFAULT_DATABASE = [CSD_Mail];
GO

USE [CSD_Mail];
GO

IF USER_ID(N'DOMINIO\svc-csd-mail') IS NULL
    CREATE USER [DOMINIO\svc-csd-mail] FOR LOGIN [DOMINIO\svc-csd-mail] WITH DEFAULT_SCHEMA = [mail];
GO

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[mail] TO [DOMINIO\svc-csd-mail];
GO
