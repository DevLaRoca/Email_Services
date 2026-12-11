# Spec — ES-1: Fase 1 — Modelo de datos (EF Core, esquema mail)

**Tipo:** código · **Impacto:** alto · **Ejecutor:** implement
**Depende de:** ES-10 — decisiones cerradas (ADR 0005: esquema `mail` dentro de la base DataInsight —pruebas `Test_DataInsight`—, adjuntos en disco)

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
`Mail.Api` gana el modelo de datos del servicio con EF Core sobre SQL Server: 6 entidades, sus enums,
`MailDbContext` mapeado **exactamente** al esquema que ya crean los scripts
`database/mail/001_crear_esquema.sql` y `002_tablas.sql` (fuente de verdad; se ejecutan conectado a la base DataInsight de cada entorno), y una migración inicial
que se registra como baseline. No hay endpoints ni lógica de negocio todavía.

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Mail.Api/Mail.Api.csproj` | modificar | `PackageReference` a ambos (sin `Version`); `Design` con `PrivateAssets="all"` |
| `Directory.Packages.props` | modificar | Agregar `Microsoft.EntityFrameworkCore.SqlServer` `10.0.15` y `Microsoft.EntityFrameworkCore.Design` `10.0.15` (grupo "Datos (Fase 1)") |
| `Mail.Api/Domain/EmailMessage.cs` | crear | Entidad (ver Contratos) |
| `Mail.Api/Domain/EmailRecipient.cs` | crear | Entidad |
| `Mail.Api/Domain/EmailAttachment.cs` | crear | Entidad |
| `Mail.Api/Domain/EmailAttempt.cs` | crear | Entidad |
| `Mail.Api/Domain/EmailTemplate.cs` | crear | Entidad |
| `Mail.Api/Domain/ApiClient.cs` | crear | Entidad |
| `Mail.Api/Domain/EmailStatus.cs` | crear | Enum |
| `Mail.Api/Domain/EmailPriority.cs` | crear | Enum (`byte`) |
| `Mail.Api/Domain/EmailLayout.cs` | crear | Enum |
| `Mail.Api/Domain/RecipientKind.cs` | crear | Enum |
| `Mail.Api/Domain/RecipientStatus.cs` | crear | Enum |
| `Mail.Api/Domain/AttachmentStorageKind.cs` | crear | Enum |
| `Mail.Api/Domain/AttemptResult.cs` | crear | Enum |
| `Mail.Api/Data/MailDbContext.cs` | crear | `DbSet`s, esquema por defecto `mail`, `ApplyConfigurationsFromAssembly` |
| `Mail.Api/Data/Configurations/EmailMessageConfiguration.cs` | crear | `IEntityTypeConfiguration<EmailMessage>` |
| `Mail.Api/Data/Configurations/EmailRecipientConfiguration.cs` | crear | idem |
| `Mail.Api/Data/Configurations/EmailAttachmentConfiguration.cs` | crear | idem |
| `Mail.Api/Data/Configurations/EmailAttemptConfiguration.cs` | crear | idem |
| `Mail.Api/Data/Configurations/EmailTemplateConfiguration.cs` | crear | idem |
| `Mail.Api/Data/Configurations/ApiClientConfiguration.cs` | crear | idem |
| `Mail.Api/Data/Migrations/20261211205914_InitialCreate.cs` | crear | Generado con `dotnet ef migrations add InitialCreate -o Data/Migrations`. No editar a mano |
| `Mail.Api/Data/Migrations/20261211205914_InitialCreate.Designer.cs` | crear | Generado (idem) |
| `Mail.Api/Data/Migrations/MailDbContextModelSnapshot.cs` | crear | Generado (snapshot del modelo) |
| `Mail.Api/Program.cs` | modificar | `builder.Services.AddDbContext<MailDbContext>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("Mail"), sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail")));` |
| `Mail.Api/appsettings.json` | modificar | `"ConnectionStrings": { "Mail": "" }` (vacío: en servidores va por `appsettings.{Entorno}.json` / variable de entorno, fuera de git) |
| `Mail.Api/Data/Migrations/.editorconfig` | crear | `generated_code = true`: excluye la migración generada de los analizadores (CA1861), según ⚠️ Impacto |
| `database/mail/002_tablas.sql` | modificar | Agrega `IX_EmailMessage_ApiClientId` e `IX_EmailMessage_TemplateId` (índices de FK que EF crea por convención) y nota de `sqlcmd -I`; paridad modelo ↔ script |
| `database/mail/004_ef_baseline.sql` | crear | Idempotente: crea `mail.__EFMigrationsHistory` (`MigrationId nvarchar(150) PK`, `ProductVersion nvarchar(32)`) si no existe e inserta la fila de `InitialCreate` (id real generado, `ProductVersion` = `10.0.15`) si no existe. Sin `USE`: se ejecuta conectado a la base destino, como 001–003. Así una base con el esquema creado por 001–002 queda "con la migración aplicada" |
| `Mail.Test/Data/MailDbContextModelTests.cs` | crear | Tests del modelo **sin BD** (ver Aceptación) |

## Contratos

Namespaces: `Mail.Api.Domain`, `Mail.Api.Data`, `Mail.Api.Data.Configurations`. Clases `public sealed`.
Fechas `DateTime` en UTC. Navegaciones de colección inicializadas (`= [];`), referencias `= null!`.

### Enums → valores en BD (deben coincidir con los `CHECK` de `002_tablas.sql`)
| Enum | Miembros | Columna | Valor guardado |
|---|---|---|---|
| `EmailStatus` | `Queued, Sending, Sent, PartiallySent, Failed, Cancelled` | `varchar(20)` | nombre tal cual (`HasConversion<string>()`) |
| `EmailPriority : byte` | `High = 0, Normal = 1, Low = 2` | `tinyint` | número |
| `EmailLayout` | `Corporativo, Ninguno` | `varchar(20)` | `corporativo`, `ninguno` (converter a minúsculas) |
| `RecipientKind` | `To, Cc, Bcc` | `varchar(3)` | `to`, `cc`, `bcc` |
| `RecipientStatus` | `Pending, Sent, Invalid, Rejected` | `varchar(20)` | nombre tal cual |
| `AttachmentStorageKind` | `Disk, Report` | `varchar(10)` | `disk`, `report` |
| `AttemptResult` | `Sent, PartiallySent, TransientError, PermanentError` | `varchar(20)` | nombre tal cual |

Converters de minúsculas: explícitos (`v => v.ToString().ToLowerInvariant()` / `Enum.Parse<T>(v, ignoreCase: true)`), no `ToString()` cultural.

### Entidades (propiedad → columna; nombres de columna = nombre de propiedad)
**`ApiClient`** → `mail.ApiClient`
`int ApiClientId` (PK, identity) · `string SourceApp` (nvarchar 100) · `string? Description` (nvarchar 200) ·
`byte[] KeyHash` (varbinary 32, único `UQ_ApiClient_KeyHash`) · `bool CanSend` (default 1) · `bool CanAdmin` (default 0) ·
`string? FromAddress` (nvarchar 320) · `string? FromName` (nvarchar 200) · `int? MaxPerMinute` · `bool Active` (default 1) ·
`DateTime? ExpiresAt` · `DateTime CreatedAt` (default `SYSUTCDATETIME()`).
Índice `IX_ApiClient_SourceApp` (SourceApp).

**`EmailTemplate`** → `mail.EmailTemplate`
`int TemplateId` (PK, identity) · `string Key` (nvarchar 100, único `UQ_EmailTemplate_Key`) · `int? LegacyTemplateId`
(único filtrado `UX_EmailTemplate_LegacyTemplateId`, `[LegacyTemplateId] IS NOT NULL`) · `string Description` (nvarchar 200) ·
`string? Subject` (nvarchar 400) · `string? Html` (nvarchar max) · `string? DefaultTo/DefaultCc/DefaultBcc` (nvarchar 1000) ·
`bool Active` (default 1) · `DateTime CreatedAt` (default `SYSUTCDATETIME()`) · `string? CreatedBy` (nvarchar 100) ·
`DateTime? UpdatedAt` · `string? UpdatedBy` (nvarchar 100).

**`EmailMessage`** → `mail.EmailMessage`
`Guid EmailId` (PK, default `NEWSEQUENTIALID()`, `ValueGeneratedOnAdd`) · `string SourceApp` (nvarchar 100) ·
`int ApiClientId` (FK `FK_EmailMessage_ApiClient`, NoAction) · `string IdempotencyKey` (nvarchar 200) ·
`int? TemplateId` (FK `FK_EmailMessage_EmailTemplate`, NoAction) · `string? FromAddress` (nvarchar 320) · `string? FromName` (nvarchar 200) ·
`string Subject` (nvarchar 400) · `string? Body` (nvarchar max) · `EmailLayout Layout` (default `'corporativo'`) ·
`string? Signature` (nvarchar 200) · `bool Sensitive` (default 0) · `EmailStatus Status` (default `'Queued'`) ·
`EmailPriority Priority` (default 1) · `int Attempts` (default 0) · `DateTime NextAttemptAt` (default `SYSUTCDATETIME()`) ·
`DateTime? SendingStartedAt` · `DateTime? SentAt` · `DateTime CreatedAt` (default `SYSUTCDATETIME()`) ·
`string? CorrelationId` (nvarchar 100) · `string? LastErrorCode` (varchar 50) · `string? LastErrorMessage` (nvarchar 2000) ·
`bool TestModeActive` (default 0) · `string? Metadata` (nvarchar max, JSON crudo) · `byte[] RowVersion` (`IsRowVersion()`).
Navegaciones: `ApiClient ApiClient`, `EmailTemplate? Template`, `ICollection<EmailRecipient> Recipients`,
`ICollection<EmailAttachment> Attachments`, `ICollection<EmailAttempt> AttemptsLog`.
Índices: único `UQ_EmailMessage_SourceApp_IdempotencyKey` (SourceApp, IdempotencyKey) ·
`IX_EmailMessage_Queue` (Status, Priority, NextAttemptAt) · `IX_EmailMessage_CreatedAt` (CreatedAt) ·
`IX_EmailMessage_SourceApp_CreatedAt` (SourceApp, CreatedAt) `INCLUDE (Status)`.
Check constraints (mismo nombre y expresión que el script): `CK_EmailMessage_Status`, `CK_EmailMessage_Priority`,
`CK_EmailMessage_Layout`, `CK_EmailMessage_Metadata`.

**`EmailRecipient`** → `mail.EmailRecipient`
`long EmailRecipientId` (PK, identity) · `Guid EmailId` (FK `FK_EmailRecipient_EmailMessage`, Cascade) ·
`string Address` (nvarchar 320) · `RecipientKind Kind` · `RecipientStatus Status` (default `'Pending'`) · `string? SmtpStatus` (nvarchar 100).
Índices `IX_EmailRecipient_EmailId`, `IX_EmailRecipient_Address`. Checks `CK_EmailRecipient_Kind`, `CK_EmailRecipient_Status`.

**`EmailAttachment`** → `mail.EmailAttachment`
`long EmailAttachmentId` (PK, identity) · `Guid EmailId` (FK `FK_EmailAttachment_EmailMessage`, Cascade) ·
`string FileName` (nvarchar 260) · `string ContentType` (nvarchar 150) · `long? SizeBytes` · `bool Inline` (default 0) ·
`string? ContentId` (nvarchar 100) · `AttachmentStorageKind StorageKind` · `string StorageRef` (nvarchar 500) · `DateTime? PurgedAt`.
Índice `IX_EmailAttachment_EmailId`. Checks `CK_EmailAttachment_StorageKind`, `CK_EmailAttachment_Inline`.

**`EmailAttempt`** → `mail.EmailAttempt`
`long EmailAttemptId` (PK, identity) · `Guid EmailId` (FK `FK_EmailAttempt_EmailMessage`, Cascade) · `DateTime StartedAt` ·
`int ElapsedMs` · `AttemptResult Result` · `string? ErrorCode` (varchar 50) · `string? ErrorMessage` (nvarchar 2000) · `string? SmtpStatus` (nvarchar 100).
Índice `IX_EmailAttempt_EmailId`. Check `CK_EmailAttempt_Result`.

Reglas comunes de mapeo: `varchar` ⇒ `IsUnicode(false)`; todas las `DateTime` ⇒ `datetime2(3)` (`HasPrecision(3)`);
nombres de PK = `PK_<Tabla>`; nombres de índice/FK/check exactamente como arriba (`HasDatabaseName`, `HasConstraintName`,
`HasCheckConstraint(nombre, sql)`). Los `DEFAULT` se declaran con `HasDefaultValueSql`/`HasDefaultValue` (EF no puede
nombrar las restricciones `DF_*`: esa diferencia de nombre se acepta).

## ⚠️ Impacto
- **Fuente de verdad = scripts SQL**, no EF. Si el modelo y `002_tablas.sql` difieren, se corrige el **modelo**; el script
  solo se toca si hay un error real en él (y entonces se avisa en el resumen final).
- La restricción única de idempotencia es una **CONSTRAINT** en el script (error SQL 2627) y EF la crea como **índice único**
  (error 2601). La Fase 3 debe capturar ambos números. Anotarlo en el XML doc de `EmailMessage.IdempotencyKey`.
- **No crear bases nuevas en servidores.** El esquema `mail` vive en DataInsight (pruebas `Test_DataInsight`).
  **Nunca** correr `dotnet ef database update` contra `Test_DataInsight` ni otra base DataInsight: las tablas
  las crea el equipo con los scripts y la migración se marca con `004_ef_baseline.sql`.
- Las comprobaciones de paridad usan bases **temporales en LocalDB local** (`mail_script_check`, `mail_ef_check`)
  que se borran al terminar. Si ya existe la base LocalDB `CSD_Mail` (de una validación anterior), no usarla.
- `TreatWarningsAsErrors` + analizadores `latest-recommended`: el código generado en `Data/Migrations` puede disparar
  advertencias; si pasa, excluir solo esa carpeta (`<Compile>`/`.editorconfig` con `generated_code = true`), no bajar el nivel global.

## Restricciones
- Sin lógica de negocio, endpoints, repositorios ni servicios: solo entidades, enums, contexto, configuración y registro DI.
- No cruzar capas: `Domain/` no referencia EF (sin atributos de EF ni `using Microsoft.EntityFrameworkCore`); todo el mapeo vive en `Data/Configurations`.
- Versiones solo en `Directory.Packages.props`.
- `Mail.Api/appsettings.Development.json` sin cambios: la cadena de desarrollo (`Test_DataInsight`) va en user-secrets (`dotnet user-secrets set ConnectionStrings:Mail "<cadena>" --project Mail.Api`). Nada de servidores ni credenciales en git.
- No modificar `database/mail/001–003` salvo error real del script (avisar).
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias.
- [ ] `dotnet test` en verde, incluyendo `MailDbContextModelTests` (sin conexión a BD; el modelo se obtiene con
      `new MailDbContext(new DbContextOptionsBuilder<MailDbContext>().UseSqlServer("Server=.;Database=x").Options).Model`), que verifican:
      las 6 entidades mapeadas en esquema `mail`; índice único de idempotencia (SourceApp, IdempotencyKey);
      índice de cola (Status, Priority, NextAttemptAt); `LegacyTemplateId` único filtrado; `Layout`/`Kind`/`StorageKind`
      se guardan en minúsculas y `Status` como texto; `RowVersion` es concurrency token.
- [ ] `dotnet ef migrations add InitialCreate -o Data/Migrations` generado; `dotnet ef migrations has-pending-model-changes` → sin cambios.
- [ ] **Paridad modelo ↔ script (LocalDB, bases temporales):** crear `mail_script_check` y correr 001–002 con
      `sqlcmd -S "(localdb)\MSSQLLocalDB" -d mail_script_check`; crear `mail_ef_check` y aplicar la migración con
      `dotnet ef database update --connection "Server=(localdb)\MSSQLLocalDB;Database=mail_ef_check;Trusted_Connection=True;TrustServerCertificate=True"`.
      Comparar columnas (nombre, tipo, longitud, precisión, nulabilidad) e índices (nombre, columnas, único, filtro) vía
      `sys.columns`/`sys.indexes`/`sys.index_columns` del esquema `mail`, excluyendo `__EFMigrationsHistory`. Cero diferencias
      salvo nombres de `DEFAULT` y constraint-vs-índice del punto ⚠️.
- [ ] `004_ef_baseline.sql` corrido dos veces sobre `mail_script_check` sin error; luego
      `dotnet ef migrations list --connection "<cadena a mail_script_check>"` muestra `InitialCreate` como aplicada.
- [ ] Bases `mail_script_check` y `mail_ef_check` borradas al terminar.
- [ ] `GET /health/live` sigue respondiendo 200 (smoke test existente en verde).

## Links
- [[SPRINT-01]]
- [[ES-10]] ← depende de (ADR 0005)
- [[ES-3]] ← usará la restricción de idempotencia (2627/2601)
- [[ES-12]] ← poblará `EmailTemplate`
