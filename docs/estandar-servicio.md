# Estándar de servicio

Lo que **todo** servicio de la plataforma debe cumplir antes de recibir tráfico de producción. Es la
respuesta a "si todo pasa por un servicio, todo puede fallar": cada punto de esta lista existe para
que una falla se detecte rápido, se entienda rápido y afecte lo menos posible.

Un servicio que no cumple un punto puede salir igual, pero el incumplimiento se anota en su
documento, en la sección "Deuda conocida", con fecha y motivo.

---

## Checklist

- [ ] §1 Ficha en el catálogo del [README](README.md#catálogo-de-servicios) y documento propio
- [ ] §2 Configuración por entorno fuera del repo; secretos fuera del código
- [ ] §3 `/health/live` y `/health/ready`, monitoreados
- [ ] §4 Logs estructurados en Seq con `CorrelationId`, `SourceApp`, `ServiceVersion`
- [ ] §4 Métricas en `/metrics` (o equivalente) con las mínimas obligatorias
- [ ] §5 API versionada `/v1`, contrato OpenAPI publicado
- [ ] §6 Cliente NuGet con timeout, reintentos y circuit breaker ya configurados
- [ ] §7 Autenticación por aplicación consumidora
- [ ] §8 SLO y alertas definidos
- [ ] §9 Runbook con al menos los fallos conocidos
- [ ] §10 Procedimiento de despliegue y vuelta atrás escrito y probado una vez

---

## 1. Documento del servicio

Cada servicio tiene un `servicio-<nombre>.md` con estas secciones, en este orden:

1. **Qué hace y qué no hace** — límites claros, para que no crezca sin control.
2. **Consumidores** — qué aplicaciones lo usan (mantener al día: es lo que se mira antes de un cambio).
3. **API** — endpoints, ejemplos de pedido y respuesta, códigos de error.
4. **Modelo de datos** — tablas propias del servicio.
5. **Configuración** — claves por entorno.
6. **Límites y protección** — tamaños máximos, concurrencia, rate limits.
7. **Observabilidad** — métricas, logs, dashboards.
8. **SLO y alertas**.
9. **Runbook**.
10. **Deuda conocida**.
11. **Historial de cambios** — versión, fecha, qué cambió, si rompe compatibilidad.

## 2. Configuración y secretos

- `appsettings.json` versionado solo con valores por defecto; `appsettings.{Entorno}.json` o
  variables de entorno en el servidor, **no en git**.
- Credenciales SMTP, de base de datos y de reportes: protegidas con DPAPI / configuración protegida
  del servidor, nunca dentro de una DLL. (Hoy la API key y la clave AES viven dentro de
  `CSD_ConfigServices`: ver `EVALUACION_ARQUITECTURA.md` §8.)
- Entornos con el mismo código que usa la librería: 102 = Producción, 103-106 = pruebas.
- El **modo prueba** (redirigir correos, limitar destinatarios) se configura en el servicio, por
  entorno. Ningún consumidor debe tener su propia lógica de modo prueba.

## 3. Salud

| Endpoint | Responde 200 si… | Lo usa |
|---|---|---|
| `GET /health/live` | el proceso está corriendo | reinicio automático (servicio de Windows / IIS) |
| `GET /health/ready` | además puede trabajar: BD accesible, SMTP o Crystal disponibles, cola no atascada | Uptime Kuma, balanceador |

- Uptime Kuma (o la herramienta que se elija) consulta `/health/ready` **cada 60 s**; dos fallos
  seguidos disparan alerta.
- La respuesta de `ready` incluye el detalle por dependencia, para diagnosticar sin entrar al servidor:

```json
{
  "status": "Unhealthy",
  "checks": {
    "database": { "status": "Healthy", "ms": 12 },
    "smtp":     { "status": "Unhealthy", "error": "Connection refused 192.168.x.x:25" },
    "queue":    { "status": "Healthy", "oldestPendingSeconds": 40 }
  },
  "version": "1.4.0"
}
```

- El servicio corre como **servicio de Windows con reinicio automático** (Recuperación: reiniciar
  al 1.º, 2.º y siguientes fallos) o en IIS con el pool siempre iniciado. Nunca dependiente de una
  sesión de usuario ni de RDP.

## 4. Logs y métricas

**Logs:** Serilog → Seq (y archivo rotado como respaldo). Propiedades obligatorias en cada evento:

| Propiedad | Origen |
|---|---|
| `CorrelationId` | header `X-Correlation-Id` del pedido; si no viene, el servicio lo genera y lo devuelve |
| `SourceApp` | aplicación consumidora, resuelta desde la API key |
| `Service`, `ServiceVersion`, `Environment`, `MachineName` | enriquecedores |

Regla: con un `CorrelationId` se tiene que poder ver en Seq toda la historia de una operación,
desde el job que la originó hasta el correo enviado.

**Métricas mínimas** (OpenTelemetry → Prometheus/Grafana, o contadores en BD si al principio no hay
Prometheus):

- `http_requests_total{endpoint, status}` y duración p50/p95.
- Profundidad de la cola y antigüedad del pedido pendiente más viejo.
- Trabajos procesados por resultado (`ok`, `fallido`, `reintento`), por `SourceApp`.
- Uso de memoria del proceso (crítico en `csd-reports`).

## 5. Versionado y contratos

- Ruta con versión mayor: `/v1/...`.
- Agregar campos opcionales o endpoints = compatible, se queda en `/v1`.
- Quitar o renombrar campos, cambiar significado = incompatible → `/v2`. `/v1` convive al menos
  **3 meses** y su retiro se anuncia a todos los consumidores de la ficha.
- Contrato OpenAPI publicado en `/swagger` en entornos de prueba.
- Los códigos de error de negocio son estables y documentados (`EMAIL_INVALID_ADDRESS`, `REPORT_NOT_FOUND`, …);
  el consumidor decide por el código, no por el texto.

Formato de error común (RFC 7807, `application/problem+json`):

```json
{
  "type": "https://csd/errors/REPORT_NOT_FOUND",
  "title": "El reporte no existe en el catálogo",
  "status": 404,
  "code": "REPORT_NOT_FOUND",
  "correlationId": "7f3c…"
}
```

## 6. Clientes

Cada servicio publica un paquete NuGet cliente (`CSD.Mail.Client`, `CSD.Reports.Client`) que
compila para `net48` y `net10.0`, así lo usan los módulos viejos y los nuevos. El cliente ya trae:

- **Timeout** de 10 s por llamada (las operaciones largas son asíncronas: se pide y se consulta).
- **Reintentos** con espera creciente (3 intentos: 1 s, 3 s, 9 s) solo ante errores transitorios
  (timeout, 5xx, 429). Nunca ante 4xx.
- **Circuit breaker**: tras 5 fallos seguidos deja de llamar 30 s y falla rápido, para no apilar
  hilos esperando a un servicio caído.
- Propagación automática de `X-Correlation-Id`.
- `Idempotency-Key` obligatoria en los métodos que crean algo.

**Regla para el consumidor:** si el servicio no responde, el consumidor **registra el fallo y
devuelve error visible** (job fallido en Hangfire, mensaje en pantalla). No inventa un plan B local
que envíe por su cuenta: eso devuelve el problema de tener la lógica repartida.

## 7. Autenticación

- Una API key **por aplicación consumidora** (no una compartida), en header `X-Api-Key`.
- El servicio guarda solo el hash; la key se entrega una vez al alta.
- La key identifica la `SourceApp`: sirve para métricas por consumidor y para cortar a uno sin
  afectar al resto.
- Rotación: dos keys válidas a la vez durante el cambio.
- Tráfico solo dentro de la red interna; HTTPS aunque sea interno.

## 8. SLO y alertas

Cada servicio define sus SLO en su documento. Alertas mínimas:

| Alerta | Condición | Severidad |
|---|---|---|
| Servicio caído | `/health/ready` falla 2 min seguidos | Alta |
| Cola atascada | pedido pendiente más viejo > umbral del servicio | Alta |
| Tasa de fallos | > 10 % de trabajos fallidos en 15 min | Media |
| Sin tráfico | 0 pedidos en horario hábil durante 2 h (puede indicar que los consumidores fallan antes de llamar) | Media |

Las alertas llegan por un canal que **no dependa del servicio alertado** (no avisar por correo
que `mail-services` está caído: usar Teams/webhook o un SMTP alternativo directo).

## 9. Runbook

Formato de cada entrada:

```
### <síntoma tal como lo ve alguien>
**Cómo confirmarlo:** consulta en Seq / métrica / endpoint.
**Causa probable:** …
**Qué hacer:** pasos numerados.
**Cuándo escalar:** …
```

Cada incidente real que no estaba en el runbook termina con una entrada nueva.

## 10. Despliegue

- Pasos escritos: compilar, publicar, copiar, reiniciar, verificar `/health/ready`.
- Vuelta atrás: conservar la versión anterior en el servidor; volver = detener, cambiar carpeta,
  iniciar. Probado al menos una vez antes del primer despliegue a producción.
- Cambios de base de datos con script versionado y compatible hacia atrás (la versión anterior del
  servicio debe seguir funcionando con el esquema nuevo).
