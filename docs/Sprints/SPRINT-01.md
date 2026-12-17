# SPRINT-01 — Modelo de datos y base de la API listos, con las decisiones de arquitectura cerradas
**Inicio:** 2026-12-11
**Fin estimado:** 2026-12-18
**Status:** ACTIVE

---

## Backlog

- [x] ES-10 — Resolver decisiones pendientes (métricas, plantillas, datos, adjuntos) — ✅ Decisiones cerradas en ADR 0005 (Prometheus+Grafana, EmailTemplate migrada con {{CLAVE}}, base CSD_Mail, adjuntos en disco vía IAttachmentStore); análisis de consumidores y plan/contrato actualizados
- [x] ES-1 — Fase 1 — Modelo de datos (EF Core, esquema mail) — ✅ Modelo EF Core en esquema mail (6 entidades, InitialCreate + baseline 004); aplicado en Test_DataInsight
- [x] ES-2 — Fase 2 — Base de la API (logging, correlación, API key, errores, OpenAPI) — ✅ Base de la API: Serilog, X-Correlation-Id, API key SHA-256 (send/admin), problem+json, OpenAPI+Scalar en Development, servicio Windows, GET /v1/whoami
- [x] ES-3 — Fase 3 — Encolado (endpoints /v1/emails) — ✅ Encolado /v1/emails: POST JSON/multipart idempotente, plantillas {{CLAVE}}, adjuntos en disco, GET/búsqueda por SourceApp, retry/cancel, rate limit por IP
- [x] ES-4 — Fase 4 — Worker y envío SMTP (cola, reintentos, modo prueba) — ✅ worker y envío SMTP: una conexión por lote, modo prueba, reintentos, recuperación de huérfanos
- [x] ES-5 — Fase 5 — Plantillas y adjuntos — ✅ diseño corporativo con firma configurable y codificada, layout ninguno, adjuntos renderId por stub con subcarpeta por app
- [x] ES-6 — Fase 6 — Salud, métricas y limpieza — ✅ Health /health/ready, métricas Prometheus /metrics, job de retención diario y EMAIL_PURGED en retry
- [x] ES-7 — Fase 7 — Cliente NuGet Mail.Client (net48 + net10.0) — ✅ Guía de integración para consumidores (sin paquete cliente): docs de servicio-correo §3.1, ADR 0005 decisión 5
- [x] ES-8 — Fase 8 — Pruebas unitarias e integración — ✅ Pruebas de flujo completo (API→worker→SMTP falso) y dos workers en paralelo sin duplicados; SMTP falso compartido
- [x] ES-18 — Preparar csd-mail para varias instancias (balanceo y alta disponibilidad) — ✅ Preparado para varias instancias: límite de envío global en SQL, candado de retención, check storage, ReverseProxy/ForwardedHeaders, índice IX_EmailAttempt_StartedAt (005), dashboard con max; versión 1.1.0
- [ ] ES-9 — Fase 9 — Despliegue y operación

---

## Detalle de issues

### ES-10 — Resolver decisiones pendientes (métricas, plantillas, datos, adjuntos)
**Tipo:** Tarea | **Puntos estimados:** 2

Fuente: `docs/plan-implementacion-correo.md` — "Decisiones pendientes (antes de Fase 5/6)".

| # | Decisión | Opciones |
|---|---|---|
| 1 | Exporter de métricas | Prometheus beta (`1.21.0-beta.1`) / contadores en BD |
| 2 | Formato de plantillas | `{{campo}}` simple / Scriban |
| 3 | Ubicación de datos | base propia `CSD_Mail` / esquema `mail` en base existente |
| 4 | Almacenamiento de adjuntos base64 | disco / BD |

**Criterios de aceptación**
- [ ] Cada decisión tomada y registrada (ADR en `docs/adr/` o actualización del plan).
- [ ] Decisión n.º 3 resuelta antes de cerrar la Fase 1.
- [ ] Decisiones n.º 1, 2 y 4 resueltas antes de iniciar Fases 5/6.

### ES-1 — Fase 1 — Modelo de datos (EF Core, esquema mail)
**Tipo:** Tarea | **Puntos estimados:** 4

Fuente: `docs/plan-implementacion-correo.md` — Fase 1. Ref: `docs/servicio-correo.md` §5, `docs/analisis-consumidores-correo.md` §6.

Base: esquema `mail` en la base DataInsight (pruebas: **`Test_DataInsight`**) — ADR 0005 revisado 2026-12-11.

**Alcance**
1. Entidades `EmailMessage`, `EmailRecipient`, `EmailAttachment`, `EmailAttempt`, `ApiClient`, `EmailTemplate`.
2. `MailDbContext`, esquema `mail`. Índices:
   - único (`SourceApp`, `IdempotencyKey`);
   - cola: (`Status`, `Priority`, `NextAttemptAt`);
   - búsqueda: `CreatedAt`.
3. `Metadata` como JSON (`nvarchar(max)`), consultable con `JSON_VALUE`.
4. Migración inicial y export como script SQL versionado (estándar §10: compatible hacia atrás).
5. `EmailTemplate`: `Key` (único), `LegacyTemplateId` (el `TemplateId` de `dbo.TemplateMail`), `Description`, `Subject`, `Html` (opcional), `DefaultTo/Cc/Bcc`, `Active`, auditoría (A#1).
6. `ApiClient`: `FromAddress` / `FromName` por defecto y permisos `send` / `admin` (A#6, A#11).
7. `EmailMessage`: `Sensitive`, `Layout`, `Signature`, `TemplateId` (A#3, A#7).
8. `EmailAttachment.Storage`: ruta en disco o `renderId` (adjuntos en disco detrás de `IAttachmentStore`).

**Criterios de aceptación**
- [ ] Las 6 entidades mapeadas en `MailDbContext` bajo el esquema `mail`.
- [ ] Índices único, de cola y de búsqueda presentes en la migración.
- [ ] `Metadata` almacenado como `nvarchar(max)` JSON.
- [ ] `EmailTemplate.LegacyTemplateId` indexado (los módulos buscan por id).
- [ ] Migración inicial aplica sobre LocalDB y existe el script SQL versionado en el repo.
- [ ] Build sin advertencias y tests en verde.

### ES-2 — Fase 2 — Base de la API (logging, correlación, API key, errores, OpenAPI)
**Tipo:** Tarea | **Puntos estimados:** 3

Fuente: `docs/plan-implementacion-correo.md` — Fase 2. Ref: `docs/estandar-servicio.md`.

**En simple:** esta fase no envía correos. Prepara lo que todos los endpoints usan: saber quién llama (API key), registrar todo con un número de rastreo (correlation id) y responder errores con un formato único.

**Alcance**
1. Serilog → Seq + archivo rotado; enriquecedores `Service`, `ServiceVersion`, `Environment`, `MachineName`.
2. Middleware `X-Correlation-Id`: leer o generar, devolver en la respuesta, poner en `LogContext`.
3. Autenticación `X-Api-Key`: hash SHA-256 contra `ApiClient` → resuelve `SourceApp`. Aceptar dos keys activas a la vez (rotación). Permiso por key: `send` (enviar/consultar) y `admin` (plantillas, Fase 10). Reemplaza la key compartida escrita en el código de ConfigServices.
4. Errores problem+json (RFC 7807) con `code` y `correlationId`.
5. OpenAPI + `/swagger` solo fuera de Producción.
6. `UseWindowsService()`.

**Criterios de aceptación**
- [ ] Logs a Seq y a archivo rotado con los 4 enriquecedores.
- [ ] Toda respuesta trae `X-Correlation-Id` (el recibido o uno generado) y aparece en los logs.
- [ ] Request sin key o con key inválida → 401 problem+json; dos keys activas del mismo cliente funcionan.
- [ ] Key sin el permiso requerido → 403 problem+json.
- [ ] Errores no controlados devuelven problem+json con `code` y `correlationId`, sin detalles internos.
- [ ] `/swagger` disponible en Development, ausente en Production.
- [ ] Tests de middleware de correlación y autenticación.

### ES-3 — Fase 3 — Encolado (endpoints /v1/emails)
**Tipo:** Tarea | **Puntos estimados:** 5

Fuente: `docs/plan-implementacion-correo.md` — Fase 3. Ref: `docs/servicio-correo.md` §3, `docs/analisis-consumidores-correo.md` §6.

**Alcance**
1. `POST /v1/emails`:
   - `body`, `template` o **ambos** (A#2): la plantilla (`key` o `legacyId`) aporta destinatarios por defecto y asunto; `body` aporta el HTML. Destinatarios del pedido + de la plantilla, sin repetir entre To/CC/BCC (A#1);
   - JSON con adjuntos base64 **o** `multipart/form-data` con archivos (A#5);
   - `sensitive: true` → cuerpo no se loguea ni se devuelve en `GET` (A#7);
   - direcciones inválidas → `invalidAddresses`; ninguna válida → `400 EMAIL_NO_VALID_RECIPIENTS`;
   - tamaño de adjuntos (`Limits:MaxAttachmentMB`);
   - `Idempotency-Key` existente → `200` con el correo existente; nueva → `202`.
2. Carrera con la misma key: capturar violación del índice único y devolver el existente.
3. `GET /v1/emails/{id}` — estado.
4. `GET /v1/emails` — búsqueda paginada por `sourceApp`, `status`, fechas, `metadata.*`.
5. `POST /v1/emails/{id}/retry` (solo `Failed`) y `POST /v1/emails/{id}/cancel` (solo `Queued`).

**Criterios de aceptación**
- [ ] `POST` nuevo → 202 y registro `Queued`; repetido con misma key → 200 con el mismo id.
- [ ] Dos `POST` concurrentes con la misma key crean un solo registro.
- [ ] Plantilla + body: destinatarios combinados sin duplicados; asunto de la plantilla si existe.
- [ ] Multipart y base64 producen el mismo resultado.
- [ ] Correo `sensitive` no expone el cuerpo en `GET` ni en logs.
- [ ] Validaciones (direcciones, tamaño, plantilla inexistente) devuelven los códigos definidos.
- [ ] Un cliente solo ve sus propios correos (`SourceApp`).
- [ ] Búsqueda paginada con filtros funcionando.
- [ ] `retry` / `cancel` rechazan estados no permitidos con 409 problem+json.

### ES-4 — Fase 4 — Worker y envío SMTP (cola, reintentos, modo prueba)
**Tipo:** Tarea | **Puntos estimados:** 5

Fuente: `docs/plan-implementacion-correo.md` — Fase 4. Ref: ADR 0002 (outbox), `docs/analisis-consumidores-correo.md` §6.

**Alcance**
1. `BackgroundService` que toma lotes con SQL directo (`UPDATE TOP (@batch) ... WITH (UPDLOCK, READPAST, ROWLOCK)`, `OUTPUT inserted.*`, `Status='Queued' AND NextAttemptAt <= SYSUTCDATETIME()`), `high` primero (CTE + `ORDER BY Priority, NextAttemptAt`).
2. Al arrancar: devolver a `Queued` los `Sending` huérfanos (> 10 min).
3. `ISmtpSender` con implementación MailKit.
4. Clasificación de errores:
   - transitorios (timeout, conexión, SMTP 4xx): reintento a 1 min, 5 min, 30 min, 2 h, 6 h → luego `Failed`;
   - permanentes (`SMTP_AUTH`, `SMTP_REJECTED` 5xx, `ATTACHMENT_UNAVAILABLE`): `Failed` sin reintento.
5. Resultado por destinatario y estado final `Sent` / `PartiallySent` / `Failed`.
6. Registrar cada intento en `EmailAttempt`.
7. Límite `Sending:MaxPerMinute` con `System.Threading.RateLimiting`.
8. Modo prueba: guardar destinatarios originales, redirigir a `TestMode:RedirectTo`, **vaciar CC y BCC**, anteponer `[PRUEBA]` al asunto, recortar a `TestMode:MaxRecipients`, marcar `testMode.active` (mismo comportamiento que `TestMode` de Tareas_Programadas, A#8).
9. Remitente: `FromAddress`/`FromName` del `ApiClient` (A#6).

**Criterios de aceptación**
- [ ] Correos `Queued` se envían y pasan a `Sent`/`PartiallySent`/`Failed` según resultado por destinatario.
- [ ] Huérfanos en `Sending` se recuperan al arrancar.
- [ ] Backoff de transitorios y fallo inmediato de permanentes probados con tests unitarios.
- [ ] Cada intento queda en `EmailAttempt`.
- [ ] Rate limit respetado.
- [ ] Modo prueba nunca envía a destinatarios reales, vacía CC/BCC y marca `[PRUEBA]`.

### ES-5 — Fase 5 — Plantillas y adjuntos
**Tipo:** Tarea | **Puntos estimados:** 4

Fuente: `docs/plan-implementacion-correo.md` — Fase 5. Ref: `docs/analisis-consumidores-correo.md` §6. Decisiones ES-10: plantillas `{{CLAVE}}` en `mail.EmailTemplate`; adjuntos en disco detrás de `IAttachmentStore`.

**Alcance**
1. Render de plantilla: reemplazo `{{CLAVE}}` en asunto y cuerpo (mismo formato que `HtmlDigestJobBase` de Tareas); valores codificados como HTML; clave sin dato → `400 TEMPLATE_DATA_MISSING`.
2. Adjuntos por `renderId`: guardar la referencia y descargar de `csd-reports` al enviar. Mientras `csd-reports` no exista: interfaz `IReportFileSource` con stub.
3. Adjuntos base64 / multipart: guardar en disco vía `IAttachmentStore` (`Attachments:Path`); destino futuro: microservicio de archivos.
4. Diseños: `layout: "corporativo" | "ninguno"` + `signature` (por defecto "Departamento de Sistemas"). Reemplaza las dos copias de `bodyMail` (ConfigServices y Tareas) (A#3).
5. Adjuntos inline (`inline: true`, `contentId`) para logos embebidos por CID (A#4).

**Criterios de aceptación**
- [ ] Envío con `template` + datos renderiza asunto y cuerpo correctamente.
- [ ] Plantilla inexistente o dato faltante → error de validación claro.
- [ ] Adjuntos `renderId` se resuelven vía `IReportFileSource` (stub) al enviar; fallo → `ATTACHMENT_UNAVAILABLE`.
- [ ] Adjuntos subidos se guardan en disco y se adjuntan al enviar.
- [ ] Layout corporativo produce el mismo HTML que hoy genera `bodyMail`.
- [ ] Imagen inline se muestra en el cliente de correo (CID).

### ES-6 — Fase 6 — Salud, métricas y limpieza
**Tipo:** Tarea | **Puntos estimados:** 3

Fuente: `docs/plan-implementacion-correo.md` — Fase 6. Decisión ES-10: métricas con Prometheus + Grafana.

**Alcance**
1. `/health/live` y `/health/ready` con checks `database`, `smtp` (conexión NOOP con caché de ~30 s) y `queue` (antigüedad del pendiente más viejo), en el formato JSON del estándar §3.
2. Métricas `mail_*` (servicio-correo.md §8) con `System.Diagnostics.Metrics` + `OpenTelemetry.Exporter.Prometheus.AspNetCore` (beta, versión fija) en `/metrics`; dashboard en Grafana.
3. Job diario de retención: cuerpo y adjuntos (archivos en disco incluidos) a los 30 días; registros completos a 1 año; limpieza de archivos huérfanos.
4. Correos `sensitive`: cuerpo borrado al quedar `Sent` (A#7).

**Criterios de aceptación**
- [ ] `/health/ready` reporta los 3 checks en el formato del estándar y devuelve 503 si alguno falla.
- [ ] Check SMTP cacheado (~30 s).
- [ ] Métricas `mail_*` expuestas en `/metrics` y visibles en Grafana.
- [ ] Job de retención borra cuerpo/adjuntos > 30 días y registros > 1 año (probado).
- [ ] Cuerpo de correos `sensitive` no existe después de `Sent`.

### ES-7 — Fase 7 — Cliente NuGet Mail.Client (net48 + net10.0)
**Tipo:** Tarea | **Puntos estimados:** 4

Fuente: `docs/plan-implementacion-correo.md` — Fase 7. Ref: `docs/analisis-consumidores-correo.md` §6–7.

**Alcance**
1. Proyecto con `<TargetFrameworks>net48;net10.0</TargetFrameworks>` y `Microsoft.NETFramework.ReferenceAssemblies` para compilar `net48`.
2. Timeout 10 s; 3 reintentos (1 s, 3 s, 9 s) solo ante 5xx / 429 / timeout; circuit breaker (5 fallos → 30 s abierto). Polly v8 o handler propio.
3. Propaga `X-Correlation-Id`; `Idempotency-Key` obligatoria en `SendAsync`.
4. `SendAsync` (devuelve id), `GetStatusAsync`, y `SendAndWaitAsync(timeout)` para quien necesite el resultado real (equivalente a `MailResult`). Mapeo `MailErrorType` ↔ `lastError.code` (A#9).
5. Separación de destinatarios por `;` con las mismas reglas que `MailAddressParser` de ConfigServices.
6. Seguro para llamadas desde ASP.NET MVC net48 (sin deadlocks: `ConfigureAwait(false)`).

**Criterios de aceptación**
- [ ] Paquete compila para net48 y net10.0.
- [ ] Reintentos solo en 5xx/429/timeout; 4xx no se reintenta.
- [ ] Circuit breaker abre tras 5 fallos durante 30 s.
- [ ] `SendAsync` exige `Idempotency-Key` y envía `X-Correlation-Id`.
- [ ] `SendAndWaitAsync` devuelve el resultado final o timeout.
- [ ] Tests unitarios de la política de reintentos y del parser de destinatarios.

### ES-8 — Fase 8 — Pruebas unitarias e integración
**Tipo:** Tarea | **Puntos estimados:** 4

Fuente: `docs/plan-implementacion-correo.md` — Fase 8.

**Alcance**
1. Unitarias: validación, clasificación de errores, backoff, modo prueba.
2. Integración: `WebApplicationFactory` + SQL Server real (LocalDB o Testcontainers) + SMTP falso (smtp4dev o Papercut en Docker).
3. Caso clave: dos workers en paralelo **no** envían el mismo correo dos veces.

**Criterios de aceptación**
- [ ] Suite unitaria cubre validación, clasificación de errores, backoff y modo prueba.
- [ ] Suite de integración corre contra SQL Server real y SMTP falso.
- [ ] Test de concurrencia de dos workers pasa de forma estable (sin envíos duplicados).
- [ ] `dotnet test` en verde.

### ES-9 — Fase 9 — Despliegue y operación
**Tipo:** Tarea | **Puntos estimados:** 3

Fuente: `docs/plan-implementacion-correo.md` — Fase 9.

**Alcance**
1. Configuración: `appsettings.json` con valores por defecto; en el servidor, `appsettings.{Entorno}.json` / variables de entorno fuera de git; contraseña SMTP con DPAPI.
2. Servicio de Windows (`sc create` + recuperación en los tres fallos); HTTPS interno.
3. Procedimiento de publicación y vuelta atrás (carpeta de la versión anterior), probado una vez.
4. Uptime Kuma sobre `/health/ready`; alertas por Teams (no por `csd-mail`) al departamento de IT: SMTP sin configurar o caído, BD caída, cola atascada > 15 min.
6. Restringir por red/IP `/health/ready` y `/metrics` (anónimos, sin rate limit; `/metrics` expone nombres de `SourceApp` y códigos de error) antes de publicar fuera de la red interna — hallazgo de seguridad #5 de ES-6.
7. Dashboard de Grafana sobre `/metrics` (ES-6).
5. Actualizar servicio-correo.md: catálogo, consumidores, historial `1.0.0`, deuda conocida.

**Criterios de aceptación**
- [ ] Ningún secreto en git; contraseña SMTP protegida con DPAPI.
- [ ] Servicio instalado con recuperación automática y HTTPS interno.
- [ ] Publicación y rollback documentados y probados una vez.
- [ ] Monitoreo en Uptime Kuma con alerta a Teams.
- [ ] `/health/ready` y `/metrics` accesibles solo desde la red interna / IPs de Prometheus y Uptime Kuma.
- [ ] Dashboard Grafana: enviados/fallidos por hora y app, cola pendiente, errores por código.
- [ ] servicio-correo.md actualizado con versión 1.0.0.

---

## Notas de sesión

<!-- Espacio para anotaciones durante el sprint -->
- 2026-12-11: Sprint abierto con todo el backlog ("de momento todo"). Goal enfocado en ES-10, ES-1 y ES-2; el resto (ES-3…ES-9, 25 de 33 pts) probablemente pase al Sprint 02.
- 2026-12-11: Análisis de consumidores (`docs/analisis-consumidores-correo.md`) → ES-1…ES-7 ampliados (Jira y este archivo); re-estimados ES-1 4, ES-3 5, ES-5 4, ES-7 4 → total 37 pts. Nuevos en backlog, **fuera de este sprint**: ES-11 (Fase 10, admin DataInsight), ES-12 (Fase 11, migración de plantillas), ES-13 (Fase 12, migración de consumidores).
- 2026-12-11: ADR 0005 decisión 3 revisada: **sin base nueva**; esquema `mail` dentro de DataInsight (pruebas `Test_DataInsight`). Scripts movidos a `database/mail/` (sin `CREATE DATABASE` ni `USE`).
