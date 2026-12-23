# Acciones del desarrollador — medir la carga y decidir cuándo escalar `mail-services` (ES-18)

Guía para saber **cuánta carga aguanta un solo nodo** y **cuándo y qué escalar**. Se hace después de la primera publicación en pruebas ([ES-9](ES-9-primera-publicacion.md)) y antes de conectar las aplicaciones para clientes. El trabajo de código para varias instancias es ES-18 (Jira); esta guía da los datos para definir su spec.

Los valores entre `<…>` son del entorno y no van al repositorio.

---

## 1. Cómo está armado hoy (un nodo)

- `POST /v1/emails` solo valida y guarda el correo en la cola (`mail.EmailMessage` en SQL Server) y responde `202`. No espera el envío.
- El worker toma tandas de `Sending:BatchSize` (20) con `UPDLOCK, READPAST`: varios workers no duplican envíos (test de ES-8).
- Si un worker se cae a medio envío, lo tomado vuelve a la cola tras `Sending:OrphanMinutes` (10 min).
- El envío está limitado a `Sending:MaxPerMinute` (120 por minuto **por instancia**), para no ser bloqueados por el servidor SMTP.
- Capacidad teórica de envío de un nodo con la configuración por defecto: **120 correos/min ≈ 7 200/hora**. El límite real casi siempre lo pone el **servidor SMTP**, no la API ni el worker.

## 2. Qué mirar (Grafana / Prometheus)

Consultas para el Grafana de pruebas (algunas ya están en el dashboard `mail-services`):

| Qué | Consulta PromQL | Sano | Señal de problema |
|---|---|---|---|
| Correos recibidos por minuto | `sum(rate(mail_enqueued_total[5m])) * 60` | — | Compararlo con los enviados |
| Correos enviados por minuto | `sum(rate(mail_sent_total[5m])) * 60` | ≈ recibidos | Se queda pegado en `MaxPerMinute` mientras la cola crece |
| Cola pendiente | `max(mail_queue_pending)` | Baja a 0 entre picos | Crece sin bajar |
| Antigüedad del más viejo | `max(mail_queue_oldest_seconds)` | < 60 s | > 300 s sostenido (alerta a 900 s) |
| Tasa de fallos SMTP | `sum(rate(mail_failed_total[15m])) / clamp_min(sum(rate(mail_sent_total[15m])) + sum(rate(mail_failed_total[15m])), 1e-9)` | < 1 % | > 10 % (alerta) |
| Fallos por código | `sum by (errorCode) (increase(mail_failed_total[1h]))` | — | `SMTP_TEMPORARY` o `SMTP_REJECTED` en aumento = límite del SMTP |
| Duración del envío p95 | `histogram_quantile(0.95, sum by (le) (rate(mail_send_duration_ms_bucket[5m])))` | < 2 000 ms | Sube con la carga = el SMTP se satura |
| Latencia de la API p95 | `histogram_quantile(0.95, sum by (le) (rate(http_server_request_duration_seconds_bucket{http_route="/v1/emails"}[5m])))` | < 0,3 s | > 1 s = la API o la base se saturan |
| Errores 5xx de la API | `sum(rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[5m]))` | 0 | Cualquier valor sostenido |
| Rechazos por rate limit | `sum(rate(http_server_request_duration_seconds_count{http_response_status_code="429"}[5m]))` | 0 | Un cliente legítimo llega a `RateLimit:PerIpPerMinute` |

Además, en el servidor (Administrador de tareas o Monitor de rendimiento): CPU y memoria del proceso `Mail.Api`, y en SQL Server la espera de bloqueos sobre `mail.EmailMessage` (pedir al DBA si hace falta).

## 3. Prueba de carga en el servidor de pruebas

Objetivo: saber cuánto recibe la API y cuánto drena el worker, **por separado**.

**Antes de empezar:**
- [ ] `TestMode:RedirectTo` con un buzón de prueba (nunca destinatarios reales).
- [ ] Avisar al responsable del servidor SMTP: la prueba manda cientos de correos y puede activar su bloqueo. Si existe un SMTP de pruebas o un relay interno, usar ese.
- [ ] API key de prueba propia, con `SourceApp` `carga` (para filtrar en Grafana y en la base).
- [ ] Una herramienta de carga en otro equipo de la red interna (por ejemplo [k6](https://k6.io) o `bombardier`).

**Paso A — solo API** (`Sending:Enabled=false` en `config\appsettings.Production.json`, reiniciar el servicio):
1. [ ] Mandar `POST /v1/emails` subiendo la carga por escalones: 10, 50, 100, 200 pedidos por segundo, 2 minutos cada uno.
2. [ ] Anotar para cada escalón: latencia p95, 5xx, 429 y CPU del proceso.
3. [ ] El límite de la API es el escalón donde el p95 pasa de 1 s o aparecen 5xx.

**Paso B — solo worker** (volver `Sending:Enabled=true`, reiniciar, **sin** mandar más pedidos):
1. [ ] El worker drena la cola acumulada en el paso A.
2. [ ] Anotar: correos enviados por minuto, p95 de envío y fallos por `errorCode`.
3. [ ] Si los enviados por minuto se quedan en `MaxPerMinute` sin fallos, el freno es nuestro límite. Si aparecen rechazos o throttling del SMTP, el freno es el servidor SMTP.

**Después:**
- [ ] Volver la configuración a la normal y reiniciar.
- [ ] Los correos de `carga` quedan en la base; la retención los borra con el tiempo (o pedir al DBA un borrado por `SourceApp = 'carga'`).

**Resultados** (llenar):

| Fecha | Escenario | Pedidos/s o correos/min | p95 | Errores | CPU | Notas |
|---|---|---|---|---|---|---|
| | API | | | | | |
| | Worker | | | | | |

## 4. Cómo decidir qué escalar

| Lo que muestran los datos | Qué hacer |
|---|---|
| Cola en 0 entre picos, `oldest` < 60 s, API p95 bajo | **Nada**. Un nodo alcanza; seguir midiendo en producción. |
| La cola crece, enviados pegados a `MaxPerMinute`, el SMTP no rechaza | Subir `Sending:MaxPerMinute` (acordado con el responsable del SMTP). Más workers no ayudan si el límite es el nuestro. |
| La cola crece y el SMTP rechaza o frena (`SMTP_TEMPORARY` / `SMTP_REJECTED` en aumento, p95 de envío alto) | El límite es el **servidor SMTP**: más remitentes/buzones, relay SMTP interno o un aumento de cuota. Agregar nodos no lo resuelve. |
| API p95 alto o 5xx con CPU alta en el proceso | Más nodos de **API** detrás de un balanceador (ES-18). |
| API p95 alto con CPU baja | El freno es **SQL Server**: revisar con el DBA (índices, bloqueos, recursos). |
| Se necesita que el servicio siga si se cae un servidor | **Dos nodos** como mínimo (ES-18) y alta disponibilidad de SQL Server (Always On, DBA). |

## 5. Antes de correr más de una instancia (ES-18)

**Ya resuelto en el código (1.1.0):** `Sending:MaxPerMinute` es global (contado en SQL), `/health/ready` revisa la carpeta de adjuntos (`storage`), la retención corre en una sola instancia a la vez, `ReverseProxy:KnownProxies`/`KnownNetworks` habilitan `ForwardedHeaders` y los paneles de cola del dashboard usan `max`.

**Acciones del desarrollador (infraestructura):**
- [ ] Correr `database/mail/005_indice_intentos.sql` en `DataInsight` (lo corres tú, no el DBA).
- [ ] Crear la carpeta compartida (UNC) para los adjuntos, con permisos para la cuenta del servicio (gMSA recomendada), y poner la ruta en `Attachments:Path` de todos los nodos.
- [ ] Mismo `Sending:MaxPerMinute` en todos los nodos.
- [ ] Balanceador interno con chequeo de `/health/live` (IIS ARR, HAProxy, o F5 o NLB si la empresa ya lo tiene) y su IP en `ReverseProxy:KnownProxies`.
- [ ] Prometheus raspando cada nodo directo, con su IP en `Monitoring:AllowedNetworks`.
- [ ] Opcional: nodos solo API (`Sending:Enabled=false`) y nodos solo worker.
- [ ] Pruebas con 2 nodos: la cola se reparte sin duplicados, el total enviado respeta `MaxPerMinute`, la IP real del cliente aparece en los logs, y apagar un nodo no corta el servicio.
- [ ] Solicitud al DBA: alta disponibilidad de SQL Server (Always On; el único punto de falla que queda).

Con los datos de las secciones 3 y 4 anotados: `/flow:start-task ES-18`.
