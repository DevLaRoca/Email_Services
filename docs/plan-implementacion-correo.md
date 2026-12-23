# Plan de implementación — `mail-services`

Referencias: [servicio-correo.md](servicio-correo.md), [estándar de servicio](estandar-servicio.md),
[ADR 0001](adr/0001-servicios-compartidos.md), [ADR 0002](adr/0002-correo-asincrono-outbox.md),
[análisis de consumidores](analisis-consumidores-correo.md) (2026-12-11: cómo se envía hoy y qué
debe cubrir `mail-services` para que la transición sea fácil; las referencias "A#n" apuntan a su §6).

Leyenda: ✅ hecho · ⬜ pendiente

---

## Fase 0 — Esqueleto ✅ (2026-11-30)

Spec: [specs/fase-0-esqueleto.md](specs/fase-0-esqueleto.md).

Solución en **.NET 10 LTS**, con el SDK 10 fijado en `global.json` (`latestPatch`, nunca el 11),
versiones centralizadas en `Directory.Packages.props`, reglas comunes en `Directory.Build.props`,
proyecto `Mail.Api` (Controllers), proyecto `Mail.Test` (xUnit v3), solución `Mail.Services.slnx`
en la raíz del repo, y una prueba de humo sobre
`/health/live`. Cada paquete se agrega en la fase que lo usa.

> Un primer intento usó el SDK 11 y paquetes con comodines y versiones 11; se borró y se reemplazó
> por este spec.

> SDK .NET 10.0.404 instalado y fijado en `global.json` (convive con el SDK 11). Resultado verificado:
> build Release sin advertencias, `dotnet test` 1/1, `GET /health/live` → 200.

> ✅ `OpenTelemetry.Exporter.Prometheus.AspNetCore` solo existe en beta (`1.21.0-beta.1`): se usa
> con versión fija y queda como deuda conocida ([ADR 0005](adr/0005-decisiones-implementacion-correo.md)).

Ambiente de desarrollo disponible: LocalDB, `sqlcmd`, Docker.

**Decisiones de base tomadas:**

- Nombres sin prefijo `Csd` (la empresa ya no lo usa): `Mail.Api`, `Mail.Test` (`Mail.Client` ya no se construye: ADR 0005, decisión 5).
- Un solo proceso .NET 10: API (Controllers) + worker (`BackgroundService`), hospedado como
  servicio de Windows.
- EF Core para modelo y migraciones; SQL directo con `UPDLOCK, READPAST` para tomar lotes de la cola.
- SMTP con MailKit.

---

## Fase 1 — Modelo de datos ⬜

1. Entidades `EmailMessage`, `EmailRecipient`, `EmailAttachment`, `EmailAttempt`, `ApiClient`
   ([servicio-correo.md §5](servicio-correo.md#5-modelo-de-datos-base-propia-csd_mail-o-esquema-mail)).
2. `MailDbContext`, esquema `mail`. Índices:
   - único (`SourceApp`, `IdempotencyKey`);
   - cola: (`Status`, `Priority`, `NextAttemptAt`);
   - búsqueda: `CreatedAt`.
3. `Metadata` como JSON (`nvarchar(max)`), consultable con `JSON_VALUE`.
4. Las tablas se crean con los scripts versionados de `database/mail/` (001 esquema, 002 tablas,
   003 permisos del servicio), ejecutados conectado a la base DataInsight de cada entorno (pruebas:
   `Test_DataInsight`). El modelo EF debe coincidir con `002_tablas.sql`; la migración
   inicial se registra como **baseline** (ya aplicada). Cambios posteriores: migración EF + script
   exportado en la misma carpeta, compatibles hacia atrás (estándar §10).
5. `EmailTemplate`: `Key` (único), `LegacyTemplateId` (el `TemplateId` de `dbo.TemplateMail`),
   `Description`, `Subject`, `Html` (opcional), `DefaultTo/Cc/Bcc`, `Active`, auditoría (A#1).
6. `ApiClient`: `FromAddress` / `FromName` por defecto y permisos `send` / `admin` (A#6, A#11).
7. `EmailMessage`: `Sensitive`, `Layout`, `Signature`, `TemplateId` (A#3, A#7).

## Fase 2 — Base de la API ⬜

1. Serilog → Seq + archivo rotado; enriquecedores `Service`, `ServiceVersion`, `Environment`,
   `MachineName`.
2. Middleware `X-Correlation-Id`: leer o generar, devolver en la respuesta, poner en `LogContext`.
3. Autenticación `X-Api-Key`: hash SHA-256 contra `ApiClient` → resuelve `SourceApp`. Aceptar dos
   keys activas a la vez (rotación). Permiso por key: `send` (enviar/consultar) y `admin`
   (administración de plantillas, Fase 10).
4. Errores problem+json (RFC 7807) con `code` y `correlationId`.
5. OpenAPI + `/swagger` solo fuera de Producción.
6. `UseWindowsService()`.

## Fase 3 — Encolado ⬜

1. `POST /v1/emails`:
   - `body`, `template` o **ambos** (A#2): la plantilla (`key` o `legacyId`) aporta destinatarios
     por defecto y asunto; `body` aporta el HTML. Destinatarios del pedido + de la plantilla, sin
     repetir entre To/CC/BCC (A#1);
   - JSON con adjuntos base64 **o** `multipart/form-data` con archivos (A#5);
   - `sensitive: true` → cuerpo no se loguea ni se devuelve en `GET` (A#7);
   - direcciones inválidas → `invalidAddresses`; ninguna válida → `400 EMAIL_NO_VALID_RECIPIENTS`;
   - tamaño de adjuntos (`Limits:MaxAttachmentMB`);
   - `Idempotency-Key` existente → `200` con el correo existente; nueva → `202`.
2. Carrera con la misma key: capturar violación del índice único y devolver el existente.
3. `GET /v1/emails/{id}` — estado (servicio-correo.md §3).
4. `GET /v1/emails` — búsqueda paginada por `sourceApp`, `status`, fechas, `metadata.*`.
5. `POST /v1/emails/{id}/retry` (solo `Failed`) y `POST /v1/emails/{id}/cancel` (solo `Queued`).

## Fase 4 — Worker y envío ⬜

1. `BackgroundService` que toma lotes con SQL directo:

   ```sql
   UPDATE TOP (@batch) m WITH (UPDLOCK, READPAST, ROWLOCK)
   SET Status = 'Sending'
   OUTPUT inserted.*
   WHERE Status = 'Queued' AND NextAttemptAt <= SYSUTCDATETIME()
   ```

   (ordenar `high` primero; p. ej. con CTE + `ORDER BY Priority, NextAttemptAt`).
2. Al arrancar: devolver a `Queued` los `Sending` huérfanos (por ejemplo, más de 10 min).
3. `ISmtpSender` con implementación MailKit.
4. Clasificación de errores:
   - **transitorios** (timeout, conexión, SMTP 4xx): reintento a 1 min, 5 min, 30 min, 2 h, 6 h →
     luego `Failed`;
   - **permanentes** (`SMTP_AUTH`, `SMTP_REJECTED` 5xx, `ATTACHMENT_UNAVAILABLE`): `Failed` sin
     reintento.
5. Resultado por destinatario y estado final `Sent` / `PartiallySent` / `Failed`.
6. Registrar cada intento en `EmailAttempt`.
7. Límite `Sending:MaxPerMinute` con `System.Threading.RateLimiting`.
8. Modo prueba: guardar destinatarios originales, redirigir a `TestMode:RedirectTo`, **vaciar CC y
   BCC**, anteponer `[PRUEBA]` al asunto, recortar a `TestMode:MaxRecipients`, marcar
   `testMode.active` (mismo comportamiento que `TestMode` de Tareas_Programadas, A#8).

## Fase 5 — Plantillas y adjuntos ⬜

1. Plantillas: `mail.EmailTemplate` con reemplazo `{{CLAVE}}`; valores codificados como HTML; clave
   sin dato → `400 TEMPLATE_DATA_MISSING` (ADR 0005).
2. Adjuntos por `renderId`: guardar la referencia y descargar de `csd-reports` al enviar. Mientras
   `csd-reports` no exista: interfaz `IReportFileSource` con stub.
3. Adjuntos base64 / multipart: guardar en disco vía `IAttachmentStore` (`Attachments:Path`).
4. Diseños: `layout: "corporativo" | "ninguno"` + `signature` (por defecto "Departamento de
   Sistemas"). Reemplaza las dos copias de `bodyMail` (ConfigServices y Tareas) (A#3).
5. Adjuntos inline (`inline: true`, `contentId`) para logos embebidos por CID (A#4).
6. Reemplazo `{{CLAVE}}` en asunto y cuerpo de plantilla — mismo formato que `HtmlDigestJobBase`
   de Tareas.

## Fase 6 — Salud, métricas, limpieza ⬜

1. `/health/live` y `/health/ready` con checks `database`, `smtp` (conexión NOOP con caché de
   ~30 s) y `queue` (antigüedad del pendiente más viejo), en el formato JSON del estándar §3.
2. Métricas `mail_*` (servicio-correo.md §8) con `System.Diagnostics.Metrics` + exporter Prometheus
   en `/metrics`; dashboard en Grafana.
3. Job diario de retención: cuerpo y adjuntos a los 30 días; registros completos a 1 año. Correos
   `sensitive`: cuerpo borrado al quedar `Sent` (A#7).

## Fase 7 — Guía de integración para consumidores ⬜

Sin paquete cliente (ADR 0005, decisión 5): el consumidor manda el correo a `POST /v1/emails` y le
basta con que el servicio lo reciba. La guía (respuestas, ejemplos `net48` y `net10.0`, qué no hacer)
está en `servicio-correo.md` §3.1.

## Fase 8 — Pruebas ⬜

1. Unitarias: validación, clasificación de errores, backoff, modo prueba.
2. Integración: `WebApplicationFactory` + SQL Server real (LocalDB) + SMTP falso en proceso (`MiniSmtpServer`).
   Motivo: Docker no corre en la máquina de desarrollo y la suite debe correr con `dotnet test` sin servicios externos.
3. Caso clave: dos workers en paralelo **no** envían el mismo correo dos veces.

## Fase 9 — Despliegue y operación ⬜

1. Configuración: `appsettings.json` con valores por defecto; en el servidor,
   `appsettings.{Entorno}.json` / variables de entorno fuera de git; contraseña SMTP con DPAPI.
2. Servicio de Windows (`sc create` + recuperación en los tres fallos); HTTPS interno.
3. Procedimiento de publicación y vuelta atrás (carpeta de la versión anterior), probado una vez.
4. Uptime Kuma sobre `/health/ready`; alertas por Teams (no por `mail-services`).
5. Actualizar servicio-correo.md: catálogo, consumidores, historial `1.0.0`, deuda conocida.

## Fase 10 — API de administración para DataInsight ⬜

DataInsight (`CSDPortal`) sigue siendo la pantalla de administración, pero contra la API (A#11).

1. `GET/POST/PUT/DELETE /v1/admin/templates` (solo keys con permiso `admin`); borrado lógico
   (`Active = false`).
2. `GET /v1/admin/smtp/status`: host, puerto, cuenta y salud — **sin contraseña**. La cuenta SMTP se
   configura en el servidor (DPAPI), no por API.
3. Auditoría de cambios de plantilla (quién y cuándo, desde `X-User` enviado por DataInsight).

## Fase 11 — Migración de plantillas ⬜

1. Script versionado que copia `dbo.TemplateMail` → `mail.EmailTemplate` (misma base DataInsight):
   `Key` generado desde `Description` (slug único), `LegacyTemplateId = TemplateId`, destinatarios y
   asunto tal cual (A#12).
2. Reporte de la migración (filas copiadas, claves generadas) para revisar con los dueños de cada
   plantilla.
3. Repetible: se puede volver a correr antes del corte sin duplicar.

## Fase 12 — Migración de consumidores ⬜

Ruta del [análisis §7](analisis-consumidores-correo.md#7-ruta-de-transición-recomendada).

> **Se replantea en ES-13:** sin `Mail.Client` (ADR 0005, decisión 5), los consumidores llaman a la API
> directo según la guía de `servicio-correo.md` §3.1. Los pasos 1 y 3 de abajo asumen el paquete y el
> adaptador en ConfigServices; se conservan como historia hasta ese issue.

1. ~~**ConfigServices**: `MailService` conserva sus firmas y, con `Mail:UseService = true`, llama a
   `Mail.Client`. `SendEmail` → `true` al quedar encolado; `SendEmailDetailed` → `SendAndWaitAsync`.
   Con el interruptor apagado sigue el SMTP actual (vuelta atrás).~~
2. **Tareas_Programadas**: NuGet nuevo; quitar `TestMode` propio; `Idempotency-Key`
   `{taskCode}:{periodo}:{destinatario}` en lugar de `SetSendDate`.
3. **PortalClientes**: implementación de `IEmailService` que llama directo a `/v1/emails`; correos con contraseña
   con `sensitive: true` (o cambiar a enlace de restablecimiento).
4. **DataInsight (CSDPortal)**: `TemplateMailsController` contra `/v1/admin/templates`; "Cuentas de
   Correo" en solo lectura.
5. **Módulos** (Modulo_Reportes, CSD_Purchasing, Modulo_IT, CSD_Crm, Modulo_Administracion): solo
   actualizar el NuGet de ConfigServices y activar el interruptor, uno por uno.
6. Retirar `dbo.ServerMail` y `dbo.TemplateMail` cuando ningún consumidor las use.

---

## Decisiones tomadas (2026-12-11, [ADR 0005](adr/0005-decisiones-implementacion-correo.md))

| # | Decisión | Elegida |
|---|---|---|
| 1 | Exporter de métricas | `/metrics` con exporter Prometheus beta (versión fija) → Prometheus + Grafana |
| 2 | Formato de plantillas | Tabla nueva `mail.EmailTemplate` con `{{CLAVE}}`, migrada desde `dbo.TemplateMail`; administrada desde DataInsight vía API |
| 3 | Ubicación de datos | Esquema `mail` dentro de la base DataInsight de cada entorno (pruebas: `Test_DataInsight`) |
| 4 | Almacenamiento de adjuntos subidos | Disco, detrás de `IAttachmentStore` (`Attachments:Path`); futuro: microservicio de archivos |
