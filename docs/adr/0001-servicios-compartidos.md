# 0001 — Correo y reportes pasan de librería a servicios HTTP

- **Estado:** Propuesto
- **Fecha:** 2026-11-30
- **Decide:** _pendiente_

## Contexto

El envío de correo (`MailService` / `MailConfig`) y la generación de reportes Crystal viven dentro de
`CSD_ConfigServices`, una librería consumida por 14 proyectos, o están copiados en cada proyecto.
Crystal aparece en al menos 6 repos (CSDPortal, Modulo_Reportes, PortalClientes, CSD_Accounting,
Modulo_Transportes, Tareas_Programadas) y el correo en al menos 8.

Problemas concretos:

- **Un arreglo no llega a nadie hasta que cada proyecto actualiza la librería.** Ejemplo: el arreglo
  de errores de correo (`MailResult`, `SendEmailDetailed`, timeout) existe en `ConfigServices`, pero
  producción de Tareas Programadas sigue en `CSD_ConfigServices 1.0.67-beta` sin él. Además hay tres
  versiones de la librería en circulación (`_modularizacion/docs/PLAN_MODULARIZACION.md`).
- **No hay visibilidad.** Si los correos fallan, el error queda en el log de cada aplicación, en cada
  servidor. Nadie puede responder "¿cuántos correos fallaron hoy en toda la empresa?".
- **Cada proyecto carga Crystal Runtime, credenciales de reportes y configuración SMTP.** Crystal
  además impide migrar esos proyectos a .NET moderno.
- **Cada proyecto reimplementa lo mismo**: modo prueba, manejo de errores SMTP, liberación de Crystal.

## Decisión

Correo y reportes se convierten en dos servicios HTTP propios, `mail-services` y `csd-reports`, con
cliente NuGet liviano. Los módulos los consumen por red en lugar de ejecutar esa lógica dentro de su
proceso. Ambos cumplen el [estándar de servicio](../estandar-servicio.md).

**Qué no se separa:** el acceso a datos y la lógica de dominio (clientes, compras, CRM, etc.) siguen
en la librería, que se modulariza según `_modularizacion`. Solo se convierten en servicio las
capacidades **transversales, con estado operativo propio y que conviene observar en un solo lugar**.
Con un equipo chico, cada servicio extra suma despliegue, monitoreo y puntos de falla: el límite
inicial es tres (correo, reportes, scheduler).

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Seguir en la librería, mejorando versionado | Resuelve la distribución de arreglos solo si todos actualizan; no da visibilidad central ni saca Crystal de cada proyecto |
| Un servicio por módulo de negocio (microservicios completos) | Demasiados despliegues para el equipo; los dominios comparten base de datos y se llamarían entre sí todo el tiempo |
| Proveedor externo de correo (SendGrid, etc.) | Puede ser el transporte detrás de `mail-services` más adelante; no reemplaza la cola, el estado ni el modo prueba centralizados |

## Consecuencias

**Mejora:**
- Un arreglo o mejora se despliega una vez y lo reciben todos los consumidores.
- Un solo lugar para ver salud, métricas e historial de correos y reportes.
- Los consumidores dejan de depender de Crystal y pueden migrar a .NET 10.
- Modo prueba y credenciales en un solo lugar por entorno.

**Empeora o cuesta:**
- Una caída del servicio afecta a todos los consumidores a la vez. Se mitiga con cola persistente,
  reintentos, health checks y alertas (README, "Qué pasa si se cae un servicio").
- Aparecen fallos de red y latencia que antes no existían.
- Hay que operar dos procesos más (despliegue, monitoreo, runbook).
- Cambiar un contrato exige coordinar con los consumidores (versionado `/v1`, `/v2`).

**Hay que vigilar:**
- Que no se agreguen responsabilidades fuera de "Qué hace" de cada servicio.
- Que la ficha de consumidores de cada servicio esté al día.
