# mail-services — cómo funciona

Esta página explica el servicio por dentro, para alguien de IT o un desarrollador nuevo. El detalle de la API, la configuración y el runbook está en [servicio-correo](servicio-correo.md).

## 1. Qué es

`mail-services` es el servicio interno de correo de la empresa. Las aplicaciones le piden un correo por HTTP, el servicio lo guarda en una cola persistente y responde enseguida; después lo envía por SMTP en segundo plano.

No decide a quién se envía (eso es del consumidor), no genera reportes y no sirve para marketing masivo. Tampoco hay un paquete cliente: cada aplicación llama a la API directo.

## 2. Recorrido de un correo

1. La aplicación hace `POST /v1/emails` con su API key (`X-Api-Key`) y una `Idempotency-Key`.
2. El servicio valida el pedido, aplica la plantilla si hay una y revisa los adjuntos.
3. Guarda el correo en la outbox (estado `Queued`) y responde `202`.
4. El worker reclama un lote de correos pendientes, respetando el límite global de envíos por minuto.
5. Envía por SMTP, con una conexión por lote.
6. El correo queda `Sent`; si el error es transitorio se reintenta con espera; si es permanente (o se agotan los intentos) queda `Failed`.

```text
Aplicación --POST /v1/emails--> API --guarda--> Base (outbox) <--reclama lote-- Worker --SMTP--> Servidor de correo
              (202 Queued)
```

## 3. Estados de un correo

| Estado | Significado |
|---|---|
| `Queued` | Encolado, esperando su turno (o su próximo reintento). |
| `Sending` | Un worker lo tomó y lo está enviando. |
| `Sent` | El servidor SMTP lo aceptó para todos los destinatarios. |
| `PartiallySent` | Algún destinatario fue rechazado. |
| `Failed` | No se pudo enviar; se puede reintentar a mano con `retry`. |
| `Cancelled` | Se canceló mientras estaba `Queued`. |

## 4. Reintentos y errores

Los errores **transitorios** (el servidor no responde, la conexión falla, un rechazo temporal 4xx) se reintentan a 1 min, 5 min, 30 min, 2 h y 6 h; si el sexto intento falla, el correo queda `Failed`. Los errores **permanentes** dejan el correo `Failed` sin reintento.

| Código | Reintento |
|---|---|
| `SMTP_TIMEOUT` | sí |
| `SMTP_CONNECTION` | sí |
| `SMTP_TEMPORARY` | sí |
| `SMTP_AUTH` | no |
| `SMTP_REJECTED` | no |
| `ATTACHMENT_UNAVAILABLE` | no (sí, si el origen del adjunto no responde) |

La lista completa y qué hacer con cada código está en [servicio-correo](servicio-correo.md).

## 5. Modo prueba

Con `TestMode:RedirectTo` configurado, el correo va solo a esas direcciones (hasta `TestMode:MaxRecipients`), sin copias ni copias ocultas. El asunto lleva el prefijo `[PRUEBA]` y el cuerpo un recuadro con el ambiente y los destinatarios originales. En producción esa clave va vacía.

## 6. Tareas de fondo

- **Worker de envío:** toma lotes de la cola y envía. Solo arranca si hay un servidor SMTP configurado.
- **Recuperación de huérfanos:** al arrancar y cada cierto tiempo, los correos que quedaron en `Sending` demasiado rato (por ejemplo, porque el proceso cayó) vuelven a `Queued`.
- **Retención diaria:** a las 2 de la mañana borra los cuerpos y adjuntos a los 30 días y los registros al año. Usa un candado en SQL para que corra en una sola instancia a la vez.

## 7. Salud y monitoreo

- `/health/live` indica que el proceso responde.
- `/health/ready` revisa base de datos, SMTP, cola y carpeta de adjuntos.
- `/metrics` expone las métricas `mail_*` para Prometheus, que se ven en Grafana.
- `/health/ready` y `/metrics` solo responden a las IP de `Monitoring:AllowedNetworks` (y al propio servidor); al resto, `404`.
- Los logs van a Seq; cada pedido lleva un `X-Correlation-Id` para seguir su rastro.

## 8. Varias instancias

Con más de un nodo, son **globales** el límite de envíos por minuto (se cuenta en SQL) y la retención (candado en SQL). **No** es global el límite de pedidos por IP: se aplica en cada instancia. Los pasos para activarlo están en [despliegue](despliegue.md).

## 9. Dónde seguir

- [servicio-correo](servicio-correo.md): contrato de la API, configuración y runbook.
- [despliegue](despliegue.md): cómo publicar, volver atrás y verificar.
- [Correo asíncrono con outbox](adr/0002-correo-asincrono-outbox.md) y [decisiones de implementación](adr/0005-decisiones-implementacion-correo.md).
