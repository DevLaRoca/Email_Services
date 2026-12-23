/*
    mail — 002: tablas del esquema mail
    Servicio: mail-services · Modelo: docs/servicio-correo.md §5 · ES-1
    Base: DataInsight de cada entorno (pruebas: Test_DataInsight). Ejecutar CONECTADO a esa base.
    Idempotente: crea solo lo que no existe. Requiere 001_crear_esquema.sql.
    Con sqlcmd usar -I (QUOTED_IDENTIFIER ON): el índice filtrado de EmailTemplate lo requiere.

    Fechas en UTC (datetime2 + SYSUTCDATETIME()).
    Prioridad: 0 = high, 1 = normal, 2 = low (el worker ordena ascendente).

    ⚠️ ES-1: el modelo de EF Core (MailDbContext) debe coincidir con este script. La migración
    inicial se registra como baseline (ya aplicada) en lugar de volver a crear las tablas.
*/
/* ---------------------------------------------------------------------------------------------
   ApiClient — una fila por API key. Una aplicación (SourceApp) puede tener dos keys activas
   durante una rotación. Solo se guarda el hash SHA-256 de la key.
--------------------------------------------------------------------------------------------- */
IF OBJECT_ID(N'mail.ApiClient', N'U') IS NULL
BEGIN
    CREATE TABLE [mail].[ApiClient]
    (
        [ApiClientId]   int            IDENTITY(1,1) NOT NULL,
        [SourceApp]     nvarchar(100)  NOT NULL,
        [Description]   nvarchar(200)  NULL,
        [KeyHash]       varbinary(32)  NOT NULL,
        [CanSend]       bit            NOT NULL CONSTRAINT [DF_ApiClient_CanSend]   DEFAULT (1),
        [CanAdmin]      bit            NOT NULL CONSTRAINT [DF_ApiClient_CanAdmin]  DEFAULT (0),
        [FromAddress]   nvarchar(320)  NULL,
        [FromName]      nvarchar(200)  NULL,
        [MaxPerMinute]  int            NULL,
        [Active]        bit            NOT NULL CONSTRAINT [DF_ApiClient_Active]    DEFAULT (1),
        [ExpiresAt]     datetime2(3)   NULL,
        [CreatedAt]     datetime2(3)   NOT NULL CONSTRAINT [DF_ApiClient_CreatedAt] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_ApiClient] PRIMARY KEY CLUSTERED ([ApiClientId]),
        CONSTRAINT [UQ_ApiClient_KeyHash] UNIQUE ([KeyHash])
    );

    CREATE INDEX [IX_ApiClient_SourceApp] ON [mail].[ApiClient] ([SourceApp]);
END
GO

/* ---------------------------------------------------------------------------------------------
   EmailTemplate — reemplaza DataInsight.dbo.TemplateMail (se migra en ES-12).
   LegacyTemplateId = TemplateId original, para que los módulos sigan buscando por id.
   Marcadores {{CLAVE}} en Subject y Html.
--------------------------------------------------------------------------------------------- */
IF OBJECT_ID(N'mail.EmailTemplate', N'U') IS NULL
BEGIN
    CREATE TABLE [mail].[EmailTemplate]
    (
        [TemplateId]        int            IDENTITY(1,1) NOT NULL,
        [Key]               nvarchar(100)  NOT NULL,
        [LegacyTemplateId]  int            NULL,
        [Description]       nvarchar(200)  NOT NULL,
        [Subject]           nvarchar(400)  NULL,
        [Html]              nvarchar(max)  NULL,
        [DefaultTo]         nvarchar(1000) NULL,
        [DefaultCc]         nvarchar(1000) NULL,
        [DefaultBcc]        nvarchar(1000) NULL,
        [Active]            bit            NOT NULL CONSTRAINT [DF_EmailTemplate_Active]    DEFAULT (1),
        [CreatedAt]         datetime2(3)   NOT NULL CONSTRAINT [DF_EmailTemplate_CreatedAt] DEFAULT (SYSUTCDATETIME()),
        [CreatedBy]         nvarchar(100)  NULL,
        [UpdatedAt]         datetime2(3)   NULL,
        [UpdatedBy]         nvarchar(100)  NULL,
        CONSTRAINT [PK_EmailTemplate] PRIMARY KEY CLUSTERED ([TemplateId]),
        CONSTRAINT [UQ_EmailTemplate_Key] UNIQUE ([Key])
    );

    CREATE UNIQUE INDEX [UX_EmailTemplate_LegacyTemplateId]
        ON [mail].[EmailTemplate] ([LegacyTemplateId])
        WHERE [LegacyTemplateId] IS NOT NULL;
END
GO

/* ---------------------------------------------------------------------------------------------
   EmailMessage — la cola (outbox) y el historial de cada correo.
--------------------------------------------------------------------------------------------- */
IF OBJECT_ID(N'mail.EmailMessage', N'U') IS NULL
BEGIN
    CREATE TABLE [mail].[EmailMessage]
    (
        [EmailId]           uniqueidentifier NOT NULL CONSTRAINT [DF_EmailMessage_EmailId] DEFAULT (NEWSEQUENTIALID()),
        [SourceApp]         nvarchar(100)  NOT NULL,
        [ApiClientId]       int            NOT NULL,
        [IdempotencyKey]    nvarchar(200)  NOT NULL,
        [TemplateId]        int            NULL,
        [FromAddress]       nvarchar(320)  NULL,
        [FromName]          nvarchar(200)  NULL,
        [Subject]           nvarchar(400)  NOT NULL,
        [Body]              nvarchar(max)  NULL,     -- NULL tras retención o al enviar un correo Sensitive
        [Layout]            varchar(20)    NOT NULL CONSTRAINT [DF_EmailMessage_Layout]        DEFAULT ('corporativo'),
        [Signature]         nvarchar(200)  NULL,
        [Sensitive]         bit            NOT NULL CONSTRAINT [DF_EmailMessage_Sensitive]     DEFAULT (0),
        [Status]            varchar(20)    NOT NULL CONSTRAINT [DF_EmailMessage_Status]        DEFAULT ('Queued'),
        [Priority]          tinyint        NOT NULL CONSTRAINT [DF_EmailMessage_Priority]      DEFAULT (1),
        [Attempts]          int            NOT NULL CONSTRAINT [DF_EmailMessage_Attempts]      DEFAULT (0),
        [NextAttemptAt]     datetime2(3)   NOT NULL CONSTRAINT [DF_EmailMessage_NextAttemptAt] DEFAULT (SYSUTCDATETIME()),
        [SendingStartedAt]  datetime2(3)   NULL,     -- para recuperar 'Sending' huérfanos al arrancar
        [SentAt]            datetime2(3)   NULL,
        [CreatedAt]         datetime2(3)   NOT NULL CONSTRAINT [DF_EmailMessage_CreatedAt]     DEFAULT (SYSUTCDATETIME()),
        [CorrelationId]     nvarchar(100)  NULL,
        [LastErrorCode]     varchar(50)    NULL,
        [LastErrorMessage]  nvarchar(2000) NULL,
        [TestModeActive]    bit            NOT NULL CONSTRAINT [DF_EmailMessage_TestModeActive] DEFAULT (0),
        [Metadata]          nvarchar(max)  NULL,
        [RowVersion]        rowversion     NOT NULL,
        CONSTRAINT [PK_EmailMessage] PRIMARY KEY CLUSTERED ([EmailId]),
        CONSTRAINT [UQ_EmailMessage_SourceApp_IdempotencyKey] UNIQUE ([SourceApp], [IdempotencyKey]),
        CONSTRAINT [FK_EmailMessage_ApiClient]     FOREIGN KEY ([ApiClientId]) REFERENCES [mail].[ApiClient] ([ApiClientId]),
        CONSTRAINT [FK_EmailMessage_EmailTemplate] FOREIGN KEY ([TemplateId])  REFERENCES [mail].[EmailTemplate] ([TemplateId]),
        CONSTRAINT [CK_EmailMessage_Status]   CHECK ([Status] IN ('Queued', 'Sending', 'Sent', 'PartiallySent', 'Failed', 'Cancelled')),
        CONSTRAINT [CK_EmailMessage_Priority] CHECK ([Priority] IN (0, 1, 2)),
        CONSTRAINT [CK_EmailMessage_Layout]   CHECK ([Layout] IN ('corporativo', 'ninguno')),
        CONSTRAINT [CK_EmailMessage_Metadata] CHECK ([Metadata] IS NULL OR ISJSON([Metadata]) = 1)
    );

    -- Cola: el worker toma Status = 'Queued' AND NextAttemptAt <= ahora, ordenado por Priority, NextAttemptAt.
    CREATE INDEX [IX_EmailMessage_Queue]
        ON [mail].[EmailMessage] ([Status], [Priority], [NextAttemptAt]);

    -- Búsqueda por fechas y por aplicación (GET /v1/emails).
    CREATE INDEX [IX_EmailMessage_CreatedAt]
        ON [mail].[EmailMessage] ([CreatedAt]);
    CREATE INDEX [IX_EmailMessage_SourceApp_CreatedAt]
        ON [mail].[EmailMessage] ([SourceApp], [CreatedAt]) INCLUDE ([Status]);
END
GO

-- Índices de las FK (EF Core los crea por convención; aquí se declaran para que el esquema coincida).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EmailMessage_ApiClientId' AND object_id = OBJECT_ID(N'mail.EmailMessage'))
    CREATE INDEX [IX_EmailMessage_ApiClientId] ON [mail].[EmailMessage] ([ApiClientId]);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EmailMessage_TemplateId' AND object_id = OBJECT_ID(N'mail.EmailMessage'))
    CREATE INDEX [IX_EmailMessage_TemplateId] ON [mail].[EmailMessage] ([TemplateId]);
GO

/* ---------------------------------------------------------------------------------------------
   EmailRecipient — destinatarios originales y resultado por destinatario.
   En modo prueba se guardan los originales; la redirección ocurre al enviar.
--------------------------------------------------------------------------------------------- */
IF OBJECT_ID(N'mail.EmailRecipient', N'U') IS NULL
BEGIN
    CREATE TABLE [mail].[EmailRecipient]
    (
        [EmailRecipientId]  bigint           IDENTITY(1,1) NOT NULL,
        [EmailId]           uniqueidentifier NOT NULL,
        [Address]           nvarchar(320)    NOT NULL,
        [Kind]              varchar(3)       NOT NULL,
        [Status]            varchar(20)      NOT NULL CONSTRAINT [DF_EmailRecipient_Status] DEFAULT ('Pending'),
        [SmtpStatus]        nvarchar(100)    NULL,
        CONSTRAINT [PK_EmailRecipient] PRIMARY KEY CLUSTERED ([EmailRecipientId]),
        CONSTRAINT [FK_EmailRecipient_EmailMessage] FOREIGN KEY ([EmailId]) REFERENCES [mail].[EmailMessage] ([EmailId]) ON DELETE CASCADE,
        CONSTRAINT [CK_EmailRecipient_Kind]   CHECK ([Kind] IN ('to', 'cc', 'bcc')),
        CONSTRAINT [CK_EmailRecipient_Status] CHECK ([Status] IN ('Pending', 'Sent', 'Invalid', 'Rejected'))
    );

    CREATE INDEX [IX_EmailRecipient_EmailId] ON [mail].[EmailRecipient] ([EmailId]);
    -- "¿Le llegó al cliente X?": búsqueda por dirección.
    CREATE INDEX [IX_EmailRecipient_Address] ON [mail].[EmailRecipient] ([Address]);
END
GO

/* ---------------------------------------------------------------------------------------------
   EmailAttachment — solo la referencia. Archivos subidos: en disco (IAttachmentStore,
   Attachments:Path). Reportes: renderId de csd-reports.
--------------------------------------------------------------------------------------------- */
IF OBJECT_ID(N'mail.EmailAttachment', N'U') IS NULL
BEGIN
    CREATE TABLE [mail].[EmailAttachment]
    (
        [EmailAttachmentId] bigint           IDENTITY(1,1) NOT NULL,
        [EmailId]           uniqueidentifier NOT NULL,
        [FileName]          nvarchar(260)    NOT NULL,
        [ContentType]       nvarchar(150)    NOT NULL,
        [SizeBytes]         bigint           NULL,
        [Inline]            bit              NOT NULL CONSTRAINT [DF_EmailAttachment_Inline] DEFAULT (0),
        [ContentId]         nvarchar(100)    NULL,
        [StorageKind]       varchar(10)      NOT NULL,
        [StorageRef]        nvarchar(500)    NOT NULL,   -- id en IAttachmentStore o renderId
        [PurgedAt]          datetime2(3)     NULL,       -- archivo borrado por retención
        CONSTRAINT [PK_EmailAttachment] PRIMARY KEY CLUSTERED ([EmailAttachmentId]),
        CONSTRAINT [FK_EmailAttachment_EmailMessage] FOREIGN KEY ([EmailId]) REFERENCES [mail].[EmailMessage] ([EmailId]) ON DELETE CASCADE,
        CONSTRAINT [CK_EmailAttachment_StorageKind] CHECK ([StorageKind] IN ('disk', 'report')),
        CONSTRAINT [CK_EmailAttachment_Inline]      CHECK ([Inline] = 0 OR [ContentId] IS NOT NULL)
    );

    CREATE INDEX [IX_EmailAttachment_EmailId] ON [mail].[EmailAttachment] ([EmailId]);
END
GO

/* ---------------------------------------------------------------------------------------------
   EmailAttempt — un registro por intento de envío.
--------------------------------------------------------------------------------------------- */
IF OBJECT_ID(N'mail.EmailAttempt', N'U') IS NULL
BEGIN
    CREATE TABLE [mail].[EmailAttempt]
    (
        [EmailAttemptId]    bigint           IDENTITY(1,1) NOT NULL,
        [EmailId]           uniqueidentifier NOT NULL,
        [StartedAt]         datetime2(3)     NOT NULL,
        [ElapsedMs]         int              NOT NULL,
        [Result]            varchar(20)      NOT NULL,
        [ErrorCode]         varchar(50)      NULL,
        [ErrorMessage]      nvarchar(2000)   NULL,
        [SmtpStatus]        nvarchar(100)    NULL,
        CONSTRAINT [PK_EmailAttempt] PRIMARY KEY CLUSTERED ([EmailAttemptId]),
        CONSTRAINT [FK_EmailAttempt_EmailMessage] FOREIGN KEY ([EmailId]) REFERENCES [mail].[EmailMessage] ([EmailId]) ON DELETE CASCADE,
        CONSTRAINT [CK_EmailAttempt_Result] CHECK ([Result] IN ('Sent', 'PartiallySent', 'TransientError', 'PermanentError'))
    );

    CREATE INDEX [IX_EmailAttempt_EmailId] ON [mail].[EmailAttempt] ([EmailId]);
END
GO
