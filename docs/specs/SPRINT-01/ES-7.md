# Spec — ES-7: Guía de integración para consumidores (sin paquete cliente)

**Tipo:** código · **Impacto:** bajo · **Ejecutor:** inline
**Depende de:** ES-3 — contrato de `/v1/emails` (ya en `develop`)

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
- **Decisión del usuario (2026-12-15):** no se publica un paquete NuGet cliente (`Mail.Client`). El consumidor solo manda el correo a `POST /v1/emails`; lo que le importa es que el servicio lo **recibió** (`202`/`200`) o lo **rechazó** (`4xx`). Enviar, reintentar contra el SMTP y diagnosticar fallos es responsabilidad exclusiva de `csd-mail` (worker, historial, logs, `/metrics`, `/health/ready`).
- El consumidor **no** reintenta, **no** consulta el estado para esperar el envío y **no** tiene plan B local. Si el servicio no responde, registra el fallo y muestra un error visible.
- ES-7 se reduce a documentación: una guía de integración con ejemplos para `net48` y `net10.0`, y el registro de la desviación del estándar §6. No hay cambios de código.

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `docs/servicio-correo.md` | modificar | Sección nueva **§3.1 "Cómo integrarse (consumidores)"** (ver *Contenido de la guía*). §1: agregar "no hay paquete cliente: los consumidores llaman a la API directo". §2 tabla de consumidores: columna de migración pasa de "NuGet ConfigServices" / "adaptador con `Mail.Client`" a "llamada directa a `/v1/emails`". §11: fila de desviación del estándar §6. §12: entrada de historial. |
| `docs/adr/0005-decisiones-implementacion-correo.md` | modificar | Decisión **5. Sin paquete cliente** (qué, por qué, consecuencia) y línea en `Revisión` con fecha 2026-12-15. Alternativa descartada en *Alternativas consideradas*: cliente NuGet con reintentos, circuit breaker y `SendAndWaitAsync` (reintroduce una librería de correo compartida y mantiene el modelo síncrono de `MailResult`). |
| `docs/plan-implementacion-correo.md` | modificar | Fase 7: reemplazar los 5 puntos por "Guía de integración en `servicio-correo.md` §3.1; sin paquete cliente (ADR 0005, decisión 5)". |
| `docs/analisis-consumidores-correo.md` | modificar | §6 fila 9 y §7: nota al inicio "Actualizado 2026-12-15: sin `Mail.Client`; los consumidores llaman a la API directo y no esperan el resultado del SMTP (ADR 0005, decisión 5)". Tachar con `~~…~~` los pasos 1 y 2 de §7 que dependían del paquete y del adaptador en ConfigServices; no borrar el texto (es historia de la decisión). |
| `docs/context/architecture-context.md` | modificar | Convenciones: "Los consumidores llaman a `/v1/emails` directo; no hay paquete cliente (ADR 0005 #5)". |

### Contenido de la guía (§3.1 de `servicio-correo.md`)
1. **Regla de oro:** recibido = responsabilidad del servicio. El consumidor no espera el envío ni consulta `GET /v1/emails/{id}` para decidir; ese endpoint es para soporte e historial.
2. **Qué mandar:** `POST /v1/emails` con `X-Api-Key` (la de la aplicación), `Idempotency-Key` (obligatoria; formato recomendado de §4) y `X-Correlation-Id` (opcional: el de la petición del usuario o del job, para seguir el rastro en Seq). JSON para correos sin adjuntos o con adjuntos chicos; `multipart/form-data` para PDF o ZIP grandes.
3. **Qué significa cada respuesta** (tabla):

   | Respuesta | Significado | Qué hace el consumidor |
   |---|---|---|
   | `202` | Recibido y encolado | Nada más. Guardar el `id` si quiere referenciarlo. |
   | `200` | Ya se había recibido (misma `Idempotency-Key`) | Igual que `202`. No es duplicado. |
   | `400` | El pedido está mal (sin destinatarios válidos, sin asunto, adjunto inválido, plantilla inexistente…) | Error de la aplicación: registrar `code` y `correlationId`, mostrar error. No reintentar sin corregir. |
   | `401` / `403` | API key inválida o sin permiso | Error de configuración: registrar y avisar. |
   | `413` | Adjuntos demasiado grandes | Igual que `400`. |
   | `429`, `5xx`, timeout, sin conexión | El servicio no está disponible | Registrar el fallo y mostrar error visible (en un job de Hangfire: que el job falle). **No** reintentar en un bucle propio ni enviar por SMTP local. |

4. **Timeout:** 10 s por llamada (estándar §6). Recibir un correo no tarda más que eso; si tarda, es caída.
5. **Jobs programados:** si un job de Hangfire falla por servicio no disponible, el reintento es el del propio Hangfire (el job completo); la `Idempotency-Key` evita correos duplicados aunque el job corra dos veces.
6. **Direcciones:** cada elemento de `to`/`cc`/`bcc` puede traer varias separadas por `;` o `,`; el servicio valida, descarta las inválidas y las informa en el historial. El consumidor no valida formato.
7. **Ejemplo `net10.0`** (`IHttpClientFactory`, cliente con nombre `csd-mail`, `BaseAddress` y `X-Api-Key` desde configuración, `Timeout = 10 s`) que envía un correo con `PostAsJsonAsync` y trata las respuestas según la tabla.
8. **Ejemplo `net48` / ASP.NET MVC** (`HttpClient` estático único, `StringContent` con JSON serializado, `await … .ConfigureAwait(false)` en cada llamada, sin `.Result` ni `.Wait()` para no bloquear MVC) y la misma lectura de respuestas. Variante `multipart/form-data` con un adjunto `Stream` (parte `email` con el JSON sin `contentBase64` y una parte de archivo cuyo `filename` coincide con `attachments[].fileName`).
9. **Qué no hacer:** reintentar en bucle, consultar el estado en bucle esperando `Sent`, enviar por SMTP propio si el servicio falla, compartir API keys entre aplicaciones, poner la API key en el código.
10. **Dónde ver por qué no salió un correo:** `GET /v1/emails/{id}` (estado, `lastError.code`), búsqueda por `metadata`, Seq por `correlationId`, `/metrics` y runbook §10.

Los ejemplos de código deben compilar mentalmente contra el contrato real (§3): nombres de campos en camelCase, `body.html`, `attachments[].fileName`/`contentType`/`contentBase64`. No inventar campos.

## ⚠️ Impacto
- **Desviación del estándar** (`docs/estandar-servicio.md` §6 pide un cliente NuGet con reintentos y circuit breaker). Se registra en `servicio-correo.md` §11 y ADR 0005. El estándar no se modifica (decisión del usuario 2026-12-15: excepción solo para `csd-mail`; `csd-reports` se decide cuando se construya).
- **Afecta a ES-13** (migración de consumidores): la ruta del análisis §7 (adaptador `MailService` en ConfigServices sobre `Mail.Client`) deja de aplicar. ES-13 se replantea al llegar a ese issue; aquí solo se deja la nota.
- **Sprint y Jira:** el alcance y los criterios de ES-7 en `docs/Sprints/SPRINT-01.md` y en Jira describen el paquete. Los actualiza el usuario (este workflow no edita el sprint).
- `nuget.config` conserva el mapeo `Mail.*` → `LRGT`: no estorba y no se toca.

## Restricciones
- Solo documentación: no crear proyectos ni tocar `Mail.Api`, `Mail.Test`, `Directory.Packages.props` ni `Mail.Services.slnx`.
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `servicio-correo.md` §3.1 cubre los 10 puntos de *Contenido de la guía*, con la tabla de respuestas y los dos ejemplos (`net10.0` y `net48`, este con variante multipart).
- [ ] Ningún documento vigente recomienda ya usar `Mail.Client` / `CSD.Mail.Client` (búsqueda `grep -rn "Mail.Client" docs` solo encuentra texto tachado, notas que dicen que ya no se construye, el ADR, el historial y archivos que son registro: specs cerrados como `docs/specs/fase-0-esqueleto.md`, `docs/LastContext/`, el estándar (no se modifica) y el sprint (lo actualiza `/flow:end-task`)).
- [ ] ADR 0005 tiene la decisión 5 y la alternativa descartada.
- [ ] `dotnet build Mail.Services.slnx -c Release` sigue sin advertencias (sin cambios de código).

## Links
- [[SPRINT-01]]
- [[ES-3]] ← depende de (contrato `/v1/emails`)
- [[ES-13]] ← afectado (migración de consumidores)
