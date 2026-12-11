-- Referencia del sistema actual (solo lectura): no ejecutar desde este repo.
-- Base: DataInsight · Exportado: 2026-12-11 · Contexto: ES-10 (decisiones 2 y 3).
USE [DataInsight]
GO

/****** Object:  Table [dbo].[TemplateMail]    Script Date: 11/12/2026 12:46:53 ******/
SET ANSI_NULLS ON
GO

SET QUOTED_IDENTIFIER ON
GO

CREATE TABLE [dbo].[TemplateMail](
    [TemplateId] [int] IDENTITY(1,1) NOT NULL,
    [Description] [varchar](200) NULL,
    [EmailTo] [varchar](200) NULL,
    [EmailCc] [varchar](200) NULL,
    [EmailBcc] [varchar](200) NULL,
    [EmailSubject] [varchar](200) NULL,
    [EmailBody] [varchar](200) NULL,
    [ModifiedDate] [datetime] NULL,
    [ModifiedBy] [int] NULL,
PRIMARY KEY CLUSTERED
(
    [TemplateId] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]
GO
