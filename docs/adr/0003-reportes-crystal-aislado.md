# 0003 — Reportes: Crystal aislado en net48, migración gradual por reporte

- **Estado:** Propuesto
- **Fecha:** 2026-11-30
- **Decide:** _pendiente_

## Contexto

Crystal Reports solo funciona en .NET Framework sobre Windows. Es lo que hoy impide migrar Tareas
Programadas y otros módulos a .NET 10 (`PLAN_MEJORAS.md`, antigua Fase 3). Los `.rpt` existentes
son muchos y rehacerlos todos de una vez no es viable.

Problemas operativos conocidos: fugas de memoria si no se libera el `ReportDocument`, límite de
trabajos de Crystal Runtime, parámetros asignados por índice (frágiles ante cambios en el `.rpt`),
credenciales de base de datos de los reportes distribuidas a cada consumidor.

## Decisión

1. `csd-reports` nace en **.NET Framework 4.8**, con Crystal adentro, como servicio de Windows que
   expone la API HTTP y procesa la cola de renders. Es el **único** proceso que carga Crystal.
2. Los consumidores piden reportes por **clave de catálogo y parámetros por nombre**; nunca por ruta
   de `.rpt` ni con credenciales.
3. El motor de cada reporte es un dato del catálogo (`engine`). Los reportes se migran **uno a uno**
   a QuestPDF (PDF) o ClosedXML (Excel), empezando por los más usados o los más problemáticos.
4. Cuando ningún reporte use `crystal`, el servicio se migra a .NET 10. El contrato HTTP no cambia.

El hosting exacto en net48 (servicio de Windows con OWIN/Web API 2 autohospedado, o API en IIS +
worker como servicio de Windows) se define al crear el repo; el criterio es que el worker no
dependa del reciclado de IIS.

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Reescribir todos los reportes antes de migrar | Meses sin entregar nada; bloquea todo lo demás |
| Mantener Crystal dentro de cada consumidor | Deja a cada consumidor atado a net48 y repite los problemas de memoria en cada uno |
| Herramienta de reporting externa (SSRS, Power BI Paginated) | Otra licencia/infraestructura; también obliga a rehacer los `.rpt`. Se puede evaluar como motor más dentro del catálogo |

## Consecuencias

**Mejora:**
- Todos los demás componentes pueden pasar a .NET 10 sin esperar a los reportes.
- Los problemas de Crystal (memoria, límites, credenciales) se manejan en un solo lugar.
- La migración de cada reporte es invisible para los consumidores.

**Empeora o cuesta:**
- Se mantiene un componente en net48 durante la transición.
- Pasar archivos por red (mitigado: `mail-services` toma el archivo directo por `renderId`).

**Hay que vigilar:**
- Memoria del proceso y límite de trabajos de Crystal.
- Que el catálogo sea la fuente de verdad: ningún consumidor nuevo con rutas a `.rpt`.
