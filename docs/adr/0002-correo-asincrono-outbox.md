# 0002 — El correo es asíncrono con cola persistente

- **Estado:** Propuesto
- **Fecha:** 2026-11-30
- **Decide:** _pendiente_

## Contexto

Hoy el envío es síncrono: el job llama a `SendEmailTask`, espera al SMTP y recibe `bool`. Si el SMTP
está lento o caído, el job espera o falla, y el correo se pierde salvo que alguien lo reenvíe a mano.
Además no hay protección contra duplicados: `SetSendDate` se escribe pero nadie lo consulta antes de
enviar (`EVALUACION_ARQUITECTURA.md` §1.3).

Si `mail-services` fuera solo un proxy HTTP síncrono hacia el SMTP, sumaría un punto de falla sin
resolver ninguno de esos problemas.

## Decisión

`POST /v1/emails` solo **valida y guarda** el correo en una tabla (outbox) y responde `202` en
milisegundos. Un worker dentro del mismo servicio envía en segundo plano, con reintentos ante
errores transitorios, y registra el resultado por destinatario. Cada pedido lleva una
`Idempotency-Key`; repetirla devuelve el correo existente sin duplicar.

La cola es una tabla de SQL Server (la infraestructura que ya existe), no un broker de mensajes.

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| HTTP síncrono (la API envía y responde con el resultado) | El llamador queda atado a la velocidad del SMTP; si el SMTP cae, el correo se pierde |
| RabbitMQ / Azure Service Bus | Otro componente que instalar y operar; SQL Server alcanza para el volumen actual (cientos a pocos miles de correos por día) |
| El consumidor escribe directo en la tabla outbox | Acopla a todos los consumidores al esquema del servicio; se pierde validación y autenticación |

## Consecuencias

**Mejora:**
- Una caída del SMTP no pierde correos: quedan en cola y salen cuando vuelve.
- Se elimina el envío duplicado por reintentos o ejecuciones repetidas.
- Estado consultable por correo y por destinatario.

**Empeora o cuesta:**
- "Aceptado" no es "enviado": un consumidor que necesite confirmación debe consultar el estado.
  El scheduler lo hace para marcar la corrida como completa.
- Si la **API** (no el SMTP) está caída, el pedido no llega a la cola: lo cubre el reintento del
  cliente y, en el scheduler, el job queda fallido y visible en Hangfire para reintentar.

**Hay que vigilar:**
- La antigüedad del pedido pendiente más viejo (`mail_queue_oldest_seconds`): es la primera señal
  de que algo anda mal.
- El crecimiento de la tabla: limpieza según retención.
