/*
    mail — 003: permisos de la cuenta del servicio de Windows
    Base: DataInsight de cada entorno (pruebas: Test_DataInsight). Ejecutar CONECTADO a esa base.
    Reemplazar [DOMINIO\svc-mail-services] por la cuenta real con la que corre mail-services en cada servidor.
    El servicio solo lee y escribe datos del esquema mail: no ve ni toca las tablas dbo de DataInsight.
    Si el login no existe en la instancia, crearlo antes (en master):
        CREATE LOGIN [DOMINIO\svc-mail-services] FROM WINDOWS;
*/
IF USER_ID(N'DOMINIO\svc-mail-services') IS NULL
    CREATE USER [DOMINIO\svc-mail-services] FOR LOGIN [DOMINIO\svc-mail-services] WITH DEFAULT_SCHEMA = [mail];
GO

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[mail] TO [DOMINIO\svc-mail-services];
GO
