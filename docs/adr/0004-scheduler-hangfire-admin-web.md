# 0004 — Scheduler nuevo en .NET 10 con Hangfire y panel web

- **Estado:** Propuesto
- **Fecha:** 2026-11-30
- **Decide:** _pendiente_
- **Reemplaza en parte:** `EVALUACION_ARQUITECTURA.md` §10 ("Quartz se queda"), que asumía conservar
  la aplicación WinForms actual.

## Contexto

Tareas Programadas es una aplicación WinForms de bandeja que depende de un login manual, de una
sesión RDP y de un reinicio forzado diario. No se levanta sola tras reiniciar el servidor. Agregar
un tipo de tarea requiere código, y la única forma de ver qué pasó es entrar al servidor a leer logs.

El objetivo cambió: interfaz web, separación en servicios (ADR 0001) y .NET 10 para todo lo que no
sea Crystal (ADR 0003). Con una reescritura, el costo de cambiar de motor de jobs ya no es el
argumento principal.

## Decisión

`csd-scheduler` es una aplicación **.NET 10** que corre como servicio de Windows y contiene:

- **Hangfire** con almacenamiento en SQL Server como motor: tareas recurrentes por cron, reintentos
  automáticos, historial de ejecuciones y dashboard (protegido, solo administradores).
- Un **panel web propio** para lo que es del negocio: alta y edición de tareas, parámetros,
  destinatarios, horarios, activar/desactivar, "ejecutar ahora". El stack del panel se elige según
  lo que el equipo ya mantiene en los otros proyectos web.
- **Tipos de tarea genéricos configurados por datos**, para que una tarea nueva no requiera código:

| Tipo | Configuración | Hoy equivale a |
|---|---|---|
| `Reporte` | reporte del catálogo + parámetros + destinatarios fijos + horario | `JobReport` |
| `ReportePorDestinatario` | reporte + SP que devuelve destinatarios + mapeo de parámetros | `MassMailJobBase` (CashReceipt, CustomerBalance, …) |
| `ResumenHtml` | consulta + plantilla + destinatarios | `HtmlDigestJobBase` (AlertOT, …) |
| `Personalizado` | clase C# que implementa `IScheduledJob`, registrada por DI | Freshwork, WhatsApp y casos especiales |

Cada ejecución resuelve los valores de fecha (`Today`, `Sequence`, …), llama a `csd-reports`,
envía con `mail-services` usando `Idempotency-Key` `{taskCode}:{periodo}:{destinatario}` y registra el
resultado real (ok / sin datos / fallido, cantidades) en su historial.

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Quartz.NET + AdoJobStore | Igual de válido como motor y acepta intervalos arbitrarios, pero no trae interfaz: historial, reintentos y dashboard habría que construirlos |
| Mantener WinForms y solo convertirlo en servicio de Windows | Resuelve disponibilidad, no la interfaz web ni la facilidad para agregar tareas |
| Windows Task Scheduler / SQL Agent | Sin historial de negocio, sin interfaz para usuarios, difícil de versionar |

## Consecuencias

**Mejora:**
- Arranca solo, sin login ni RDP; reinicio automático como servicio de Windows.
- Historial, fallos y reintentos visibles desde el navegador.
- La mayoría de las tareas nuevas se crean desde el panel, sin desplegar código.

**Empeora o cuesta:**
- Reescritura: la lógica de triggers de `Scheduler.currentScheduledJob` se traduce a cron.
- **Hangfire solo acepta cron.** Las tareas `ScheduledTaskConstant` ("cada N minutos") solo se
  expresan exactas si N divide 60 o es múltiplo de 60. **Pendiente:** consultar en la base qué
  valores existen hoy; si hay casos como 90 minutos, se resuelven con un job "despachador" cada
  minuto que decide qué tareas toca ejecutar.
- Convivencia: la app vieja y la nueva corren a la vez durante la migración; una tarea se activa en
  una sola de las dos (columna de "motor" en `ScheduledTask` o desactivarla en la vieja).

**Hay que vigilar:**
- Que el dashboard de Hangfire no quede expuesto sin autenticación.
- Que "ejecutar ahora" pase por Hangfire (mismo camino que lo programado), no por un atajo.
