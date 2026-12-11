# 0005 — Decisiones de implementación de `csd-mail`: métricas, plantillas, datos y adjuntos

- **Estado:** Aceptado
- **Fecha:** 2026-12-11
- **Decide:** Carlos Toscano (ES-10)
- **Revisión:** 2026-12-11 — decisión 3 cambiada de base propia `CSD_Mail` a esquema `mail` dentro de
  la base DataInsight existente (pedido del equipo: no crear otra base). Aún no había nada construido.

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
3. **Datos:** esquema **`mail` dentro de la base DataInsight** de cada entorno (pruebas:
   `Test_DataInsight`). El servicio solo lee y escribe en el esquema `mail`: su usuario tiene permisos
   únicamente sobre ese esquema y no toca las tablas `dbo` de DataInsight.
4. **Adjuntos subidos (base64 / multipart):** en **disco**, detrás de la interfaz `IAttachmentStore`
   (guardar / leer / borrar por id), con carpeta configurable `Attachments:Path`. Destino futuro:
   microservicio de archivos, como otra implementación de la misma interfaz.

## Alternativas consideradas

| Decisión | Alternativa | Por qué no |
|---|---|---|
| 1 | Contadores en BD | Escrituras extra en cada envío, sin Grafana, y hay que reescribir al pasar a Prometheus |
| 2 | Reutilizar `dbo.TemplateMail` tal cual | Cuerpo de 200 caracteres, sin clave de texto, `varchar`, y ata el servicio al esquema `dbo` de otra aplicación |
| 2 | Scriban | Bucles y condiciones que nadie pide hoy; más superficie. Se reevalúa si aparece una plantilla con listas |
| 3 | Base propia `CSD_Mail` | Elegida al principio y descartada: el equipo no quiere administrar otra base (alta en cada servidor, respaldos, permisos) |
| 4 | Adjuntos en BD (`varbinary(max)`) | El equipo ya guarda adjuntos en disco y apunta a un servicio de archivos; la interfaz permite cambiar sin tocar API ni worker |

## Consecuencias

**Mejora:** el modelo de datos (ES-1) puede empezar; las plantillas actuales se conservan con su id
para que los módulos migren sin cambios; métricas listas para Grafana; el almacenamiento de adjuntos
se puede cambiar por el servicio de archivos sin tocar el resto.

**Empeora o cuesta:**
- El servicio **comparte base con DataInsight**: respaldo, restauración y ventanas de mantenimiento
  son las de esa base; un problema de DataInsight (bloqueos, espacio, caída) afecta al correo, y la
  retención del esquema `mail` (job diario) genera carga en la misma base. Se acepta a cambio de no
  administrar otra base (desviación de ADR 0001, se anota en la deuda conocida del servicio).
- Ventaja: la migración de plantillas (Fase 11) es dentro de la misma base (`dbo.TemplateMail` →
  `mail.EmailTemplate`), sin consultas entre bases.
- El exporter es **prerelease**: se registra como deuda conocida hasta que salga estable.
- Adjuntos en disco: ruta por entorno, permisos de escritura para la cuenta del servicio y limpieza
  de archivos huérfanos en el job de retención; el respaldo de esa carpeta va aparte del de la BD.

**Hay que vigilar:**
- Que el script de migración de plantillas (Fase 11) sea repetible y que DataInsight deje de escribir
  en `dbo.TemplateMail` al pasar a la API, para no tener dos fuentes.
- La versión estable del exporter Prometheus, para quitar la deuda.
- El tamaño de las tablas `mail.*` dentro de DataInsight (cuerpos HTML, 30 días) y que la retención corra
  fuera del horario de mayor uso de DataInsight.
- Que ningún otro sistema escriba en el esquema `mail`: es del servicio.
