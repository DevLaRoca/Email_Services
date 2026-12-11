# 0005 — Decisiones de implementación de `csd-mail`: métricas, plantillas, datos y adjuntos

- **Estado:** Aceptado
- **Fecha:** 2026-12-11
- **Decide:** Carlos Toscano (ES-10)

## Contexto

El [plan de implementación](../plan-implementacion-correo.md) dejaba cuatro decisiones abiertas que
bloqueaban el modelo de datos (Fase 1), las plantillas y adjuntos (Fase 5) y la observabilidad
(Fase 6). Para decidirlas se revisó cómo se envía correo hoy
([análisis de consumidores](../analisis-consumidores-correo.md)) y las tablas actuales de la base
`DataInsight` (`docs/legacy-db/DataInsight/`):

- `dbo.ServerMail`: configuración SMTP (host, puerto, cuenta, contraseña en `varchar(200)` con
  codificación reversible). No hay tabla de correos enviados.
- `dbo.TemplateMail`: plantillas = destinatarios fijos (`EmailTo/Cc/Bcc`) + asunto + cuerpo, todo
  `varchar(200)`, clave `int` identity. Los módulos las buscan por `TemplateId` o por `Description`;
  el cuerpo casi siempre lo arma el consumidor. Se administran desde DataInsight (`CSDPortal`,
  `TemplateMailsController`).
- Tareas_Programadas ya usa marcadores `{{CLAVE}}` en sus resúmenes HTML.
- Hoy los adjuntos se guardan en disco; existe un servicio de archivos en otro proyecto que podría
  extraerse.
- PortalClientes ya usa `OpenTelemetry.Exporter.Prometheus.AspNetCore` (beta); el equipo usará
  Prometheus + Grafana.

## Decisión

1. **Métricas:** instrumentación con `System.Diagnostics.Metrics` y exposición en `/metrics` con
   `OpenTelemetry.Exporter.Prometheus.AspNetCore` `1.21.0-beta.1` (versión fija). Prometheus raspa
   el endpoint y Grafana grafica.
2. **Plantillas:** tabla nueva `mail.EmailTemplate` (clave de texto `Key`, `LegacyTemplateId`,
   `Description`, `Subject`, `Html` opcional, `DefaultTo/Cc/Bcc`, `Active`, auditoría) con reemplazo
   simple `{{CLAVE}}` y valores codificados como HTML. Se puebla con un script que migra
   `dbo.TemplateMail` (Fase 11). DataInsight sigue siendo la pantalla de administración, contra
   `/v1/admin/templates` (Fase 10).
3. **Datos:** base propia **`CSD_Mail`**, esquema `mail`. El servicio no lee ni escribe en
   `DataInsight`.
4. **Adjuntos subidos (base64 / multipart):** en **disco**, detrás de la interfaz `IAttachmentStore`
   (guardar / leer / borrar por id), con carpeta configurable `Attachments:Path`. Destino futuro:
   microservicio de archivos, como otra implementación de la misma interfaz.

## Alternativas consideradas

| Decisión | Alternativa | Por qué no |
|---|---|---|
| 1 | Contadores en BD | Escrituras extra en cada envío, sin Grafana, y hay que reescribir al pasar a Prometheus |
| 2 | Reutilizar `dbo.TemplateMail` tal cual | Cuerpo de 200 caracteres, sin clave de texto, `varchar`, y obliga al servicio a depender de `DataInsight` |
| 2 | Scriban | Bucles y condiciones que nadie pide hoy; más superficie. Se reevalúa si aparece una plantilla con listas |
| 3 | Esquema `mail` dentro de `DataInsight` | Acopla despliegue, respaldo, permisos y retención con otra aplicación (contra ADR 0001) |
| 4 | Adjuntos en BD (`varbinary(max)`) | El equipo ya guarda adjuntos en disco y apunta a un servicio de archivos; la interfaz permite cambiar sin tocar API ni worker |

## Consecuencias

**Mejora:** el modelo de datos (ES-1) puede empezar; las plantillas actuales se conservan con su id
para que los módulos migren sin cambios; métricas listas para Grafana; el almacenamiento de adjuntos
se puede cambiar por el servicio de archivos sin tocar el resto.

**Empeora o cuesta:**
- Hay que **crear la base `CSD_Mail`** en los servidores de prueba y producción (en desarrollo,
  LocalDB).
- El exporter es **prerelease**: se registra como deuda conocida hasta que salga estable.
- Adjuntos en disco: ruta por entorno, permisos de escritura para la cuenta del servicio y limpieza
  de archivos huérfanos en el job de retención; el respaldo de esa carpeta va aparte del de la BD.

**Hay que vigilar:**
- Que el script de migración de plantillas (Fase 11) sea repetible y que DataInsight deje de escribir
  en `dbo.TemplateMail` al pasar a la API, para no tener dos fuentes.
- La versión estable del exporter Prometheus, para quitar la deuda.
