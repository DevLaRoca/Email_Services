-- Referencia del sistema actual (solo lectura): no ejecutar desde este repo.
-- Base: DataInsight · Exportado: 2026-12-11 · Contexto: ES-10 (decisiones 2 y 3).
USE [DataInsight]
GO

/****** Object:  Table [dbo].[ServerMail]    Script Date: 11/12/2026 12:46:21 ******/
SET ANSI_NULLS ON
GO

SET QUOTED_IDENTIFIER ON
GO

CREATE TABLE [dbo].[ServerMail](
    [ServerMailCode] [int] IDENTITY(1,1) NOT NULL,
    [ServerMailHost] [varchar](200) NULL,
    [ServerMailPort] [int] NULL,
    [ServerMailAddress] [varchar](200) NULL,
    [ServerMailPassword] [varchar](200) NULL,
    [CreatedDate] [datetime] NULL,
    [CreatedBy] [int] NULL,
    [UpdatedDate] [datetime] NULL,
    [UpdatedBy] [int] NULL,
 CONSTRAINT [PK_ServerMail] PRIMARY KEY CLUSTERED
(
    [ServerMailCode] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]
GO
