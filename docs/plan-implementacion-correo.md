# Plan de implementación — `csd-mail`

Referencias: [servicio-correo.md](servicio-correo.md), [estándar de servicio](estandar-servicio.md),
[ADR 0001](adr/0001-servicios-compartidos.md), [ADR 0002](adr/0002-correo-asincrono-outbox.md).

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

> ⚠️ `OpenTelemetry.Exporter.Prometheus.AspNetCore` solo existe en beta (`1.21.0-beta.1`).
> Decidir: usarlo con prerelease, o empezar con contadores en BD (permitido por el estándar §4).

Ambiente de desarrollo disponible: LocalDB, `sqlcmd`, Docker.

**Decisiones de base tomadas:**

- Nombres sin prefijo `Csd` (la empresa ya no lo usa): `Mail.Api`, `Mail.Test`, `Mail.Client`.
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
4. Migración inicial y export como script SQL versionado (estándar §10: compatible hacia atrás).

## Fase 2 — Base de la API ⬜

1. Serilog → Seq + archivo rotado; enriquecedores `Service`, `ServiceVersion`, `Environment`,
   `MachineName`.
2. Middleware `X-Correlation-Id`: leer o generar, devolver en la respuesta, poner en `LogContext`.
3. Autenticación `X-Api-Key`: hash SHA-256 contra `ApiClient` → resuelve `SourceApp`. Aceptar dos
   keys activas a la vez (rotación).
4. Errores problem+json (RFC 7807) con `code` y `correlationId`.
5. OpenAPI + `/swagger` solo fuera de Producción.
6. `UseWindowsService()`.

## Fase 3 — Encolado ⬜

1. `POST /v1/emails`:
   - validar `body` **o** `template`;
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
8. Modo prueba: guardar destinatarios originales, redirigir a `TestMode:RedirectTo`, recortar a
   `TestMode:MaxRecipients`, marcar `testMode.active`.

## Fase 5 — Plantillas y adjuntos ⬜

1. Formato de plantilla — **pendiente** (el doc no lo define). Propuesta: tabla `EmailTemplate`
   (key, subject, html) con reemplazo simple `{{campo}}`, o Scriban.
2. Adjuntos por `renderId`: guardar la referencia y descargar de `csd-reports` al enviar. Mientras
   `csd-reports` no exista: interfaz `IReportFileSource` con stub.
3. Adjuntos base64: guardar en disco o BD según `storage`.

## Fase 6 — Salud, métricas, limpieza ⬜

1. `/health/live` y `/health/ready` con checks `database`, `smtp` (conexión NOOP con caché de
   ~30 s) y `queue` (antigüedad del pendiente más viejo), en el formato JSON del estándar §3.
2. Métricas `mail_*` (servicio-correo.md §8) con `System.Diagnostics.Metrics` + exporter según la
   decisión pendiente n.º 1.
3. Job diario de retención: cuerpo y adjuntos a los 30 días; registros completos a 1 año.

## Fase 7 — Cliente NuGet `Mail.Client` ⬜

1. Proyecto con `<TargetFrameworks>net48;net10.0</TargetFrameworks>` y
   `Microsoft.NETFramework.ReferenceAssemblies` para compilar `net48`.
2. Timeout 10 s; 3 reintentos (1 s, 3 s, 9 s) solo ante 5xx / 429 / timeout; circuit breaker
   (5 fallos → 30 s abierto). Polly v8 o handler propio.
3. Propaga `X-Correlation-Id`; `Idempotency-Key` obligatoria en `SendAsync`.

## Fase 8 — Pruebas ⬜

1. Unitarias: validación, clasificación de errores, backoff, modo prueba.
2. Integración: `WebApplicationFactory` + SQL Server real (LocalDB o Testcontainers) + SMTP falso
   (smtp4dev o Papercut en Docker).
3. Caso clave: dos workers en paralelo **no** envían el mismo correo dos veces.

## Fase 9 — Despliegue y operación ⬜

1. Configuración: `appsettings.json` con valores por defecto; en el servidor,
   `appsettings.{Entorno}.json` / variables de entorno fuera de git; contraseña SMTP con DPAPI.
2. Servicio de Windows (`sc create` + recuperación en los tres fallos); HTTPS interno.
3. Procedimiento de publicación y vuelta atrás (carpeta de la versión anterior), probado una vez.
4. Uptime Kuma sobre `/health/ready`; alertas por Teams (no por `csd-mail`).
5. Actualizar servicio-correo.md: catálogo, consumidores, historial `1.0.0`, deuda conocida.

---

## Decisiones pendientes (antes de Fase 5/6)

| # | Decisión | Opciones |
|---|---|---|
| 1 | Exporter de métricas | Prometheus beta / contadores en BD |
| 2 | Formato de plantillas | `{{campo}}` simple / Scriban |
| 3 | Ubicación de datos | base propia `CSD_Mail` / esquema `mail` en base existente |
| 4 | Almacenamiento de adjuntos base64 | disco / BD |
