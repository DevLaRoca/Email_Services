# Spec — ES-5: Plantillas y adjuntos: diseño corporativo, firma y adjuntos renderId

**Tipo:** código · **Impacto:** alto · **Ejecutor:** implement
**Depende de:** ES-4 — `MimeMessageFactory`, `EmailDispatcher`, `SmtpErrorClassifier` (commit `963a0ae`)

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
Lo que ya quedó hecho en ES-3/ES-4 y **no** se toca: render `{{CLAVE}}` de plantillas (`TemplateRenderer`), adjuntos base64/multipart en disco (`IAttachmentStore`) e inline por CID (`LinkedResources`).

Lo nuevo:
1. **Diseño corporativo.** Al enviar, si `Layout = Corporativo` (el valor por defecto), el cuerpo va dentro del mismo HTML que hoy genera `bodyMail` de `ConfigServices/Config/MailConfig.cs` (barra azul "LRGT", caja blanca, firma, pie "no responda"). Con `Layout = Ninguno` el cuerpo sale tal cual.
2. **Firma.** `signature` omitida → la firma por defecto, **configurable** en `Layout:DefaultSignature` (valor inicial "Departamento de Sistemas"); vacía (o de 1 carácter, compatibilidad con el truco actual) → sin bloque de firma; cualquier otro texto → esa firma, **codificada como HTML**.
3. **Adjuntos `renderId`.** Se resuelven al enviar con `IReportFileSource`. Mientras `csd-reports` no exista, la implementación es un stub que lee `{Reports:StubPath}/{sourceApp}/{renderId}.pdf`. No existe → `ATTACHMENT_UNAVAILABLE` (permanente); servicio caído → transitorio.

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Mail.Api/Sending/EmailLayoutRenderer.cs` | crear | `static` — envuelve el contenido en el diseño corporativo y arma el bloque de firma. Copia literal del HTML de `bodyMail` (ver Contratos). Incluye `LayoutOptions` |
| `Mail.Api/Sending/MimeMessageFactory.cs` | modificar | `Build` → `BuildAsync`: aplica `EmailLayoutRenderer` (la nota de modo prueba va **dentro** del diseño, antes del contenido) y resuelve adjuntos `Report` con `IReportFileSource` |
| `Mail.Api/Sending/EmailDispatcher.cs` | modificar | `factory.Build(...)` → `await factory.BuildAsync(..., ct)`. Nada más |
| `Mail.Api/Sending/SmtpErrorClassifier.cs` | modificar | `ReportSourceUnavailableException` → `(SendCodes.AttachmentUnavailable, true)` (transitorio) |
| `Mail.Api/Sending/SendingSetup.cs` | modificar | `Configure<ReportsOptions>("Reports")`, `Configure<LayoutOptions>("Layout")` y `AddSingleton<IReportFileSource, FolderReportFileSource>()` |
| `Mail.Api/Storage/IReportFileSource.cs` | crear | Interfaz + `ReportFile` + `ReportSourceUnavailableException` (ver Contratos) |
| `Mail.Api/Storage/FolderReportFileSource.cs` | crear | Stub hasta `csd-reports`: lee `{StubPath}/{sourceApp}/{renderId}.pdf`. Incluye `ReportsOptions` |
| `Mail.Api/appsettings.json` | modificar | Secciones `"Reports": { "StubPath": "" }` y `"Layout": { "DefaultSignature": "Departamento de Sistemas" }` |
| `Mail.Test/Sending/EmailLayoutRendererTests.cs` | crear | Unit (ver Aceptación) |
| `Mail.Test/Sending/Fixtures/bodymail-legacy.html` | crear | Salida esperada del diseño con contenido `<p>Contenido</p>` y firma por defecto: copia exacta de `bodyMail` con esos valores. Marcar como `CopyToOutputDirectory` en el csproj de test **o** leerla con ruta relativa al archivo de test (lo que ya use el proyecto; si no hay patrón, `CopyToOutputDirectory`) |
| `Mail.Test/Mail.Test.csproj` | modificar | Solo si se usa `CopyToOutputDirectory` para el fixture |
| `Mail.Test/Sending/FolderReportFileSourceTests.cs` | crear | Tests del stub (vacío, presente, `..`) |
| `Mail.Test/Sending/SmtpErrorClassifierTests.cs` | modificar | Caso `ReportSourceUnavailableException` → transitorio |
| `Mail.Test/Sending/FakeReportFileSource.cs` | crear | Diccionario `renderId → bytes`; opción de lanzar `ReportSourceUnavailableException` |
| `Mail.Test/Sending/MimeMessageFactoryTests.cs` | modificar | Constructor y `BuildAsync`; `Build_AdjuntoReport_Lanza` pasa a cubrir los 3 casos de reporte; casos de diseño |
| `Mail.Test/Sending/EmailDispatcherTests.cs` | modificar | Constructor del factory; `AdjuntoReport_FallaConAttachmentUnavailable` queda (reporte inexistente) y se agregan reporte encontrado → `Sent` y servicio caído → `Queued` |
| `docs/servicio-correo.md` | modificar | §4/§6: diseño y firma (reglas de arriba), `renderId` resuelto al enviar; §7: `Reports:StubPath` y `Layout:DefaultSignature`; §11: quitar la deuda "renderId falla hasta ES-5" y agregar las deudas de ⚠️ |
| `docs/context/architecture-context.md` | modificar | "Dónde va cada cosa": `Storage/` también tiene `IReportFileSource` (stub `FolderReportFileSource` hasta `csd-reports`) |

## Contratos

**`Mail.Api/Storage/IReportFileSource.cs`**
```csharp
namespace Mail.Api.Storage;

public interface IReportFileSource
{
    /// Abre el archivo de un reporte generado. null si no existe o no pertenece a sourceApp (permanente).
    /// Lanza ReportSourceUnavailableException si el origen no responde (transitorio: se reintenta).
    /// El llamador libera ReportFile.Content.
    Task<ReportFile?> OpenAsync(string renderId, string sourceApp, CancellationToken ct);
}

public sealed record ReportFile(Stream Content, string ContentType);

public sealed class ReportSourceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
```

**`Mail.Api/Storage/FolderReportFileSource.cs`**
```csharp
public sealed class ReportsOptions
{
    /// Carpeta del stub. Vacía → ningún reporte existe (todo renderId da ATTACHMENT_UNAVAILABLE).
    public string StubPath { get; set; } = "";
}

public sealed class FolderReportFileSource(IOptions<ReportsOptions> options) : IReportFileSource
```
- `StubPath` vacío → `null`.
- `renderId` o `sourceApp` que no cumplan `^[A-Za-z0-9_-]{1,100}$` → `null` (defensa: `renderId` ya se valida al encolar).
- Ruta = `Path.GetFullPath(Path.Combine(StubPath, sourceApp, renderId + ".pdf"))` (subcarpeta por app: cambio aprobado en la revisión, hallazgo de seguridad #1); si no empieza con la raíz + separador → `null`.
- No existe → `null`. Existe → `new ReportFile(File.OpenRead(ruta), "application/pdf")`.
- Una app solo ve los reportes de su subcarpeta.

**`Mail.Api/Sending/EmailLayoutRenderer.cs`**
```csharp
public sealed class LayoutOptions
{
    /// Firma cuando el pedido no trae `signature`.
    public string DefaultSignature { get; set; } = "Departamento de Sistemas";
}

public static class EmailLayoutRenderer
{
    /// Layout Ninguno → content sin cambios. Corporativo → content dentro del diseño.
    public static string Render(string content, EmailLayout layout, string? signature, string defaultSignature);
}
```
Reglas de firma (en `Corporativo`):
- `signature is null` → `defaultSignature` (que a su vez sigue las dos reglas siguientes: vacía en config → sin firma).
- `signature.Trim().Length <= 1` → sin bloque de firma (`signatureBlock = ""`).
- otro → `HtmlEncoder.Default.Encode(signature)`.

HTML: **copia literal** de `bodyMail` en `ConfigServices/Config/MailConfig.cs` (líneas 332–378), donde `{CONTENT}` es `content` sin codificar (ya es HTML) y `{SIGNATURE_BLOCK}` el bloque de firma o vacío. Usar raw string literal (`"""`) e interpolación `$$"""…{{content}}…"""` o concatenación; las comillas simples del HTML se conservan:

```html
<html>
            <head>
                <meta http-equiv='Content-Type' content='text/html; charset=utf-8'>
                <meta name='viewport' content='width=device-width, initial-scale=1.0'>
            </head>
            <body style='margin:0;padding:0;background-color:#f4f4f4;font-family:Segoe UI,Helvetica,sans-serif;'>
                <center style='width:100%;min-width:580px;'>
                    <table width='584' cellpadding='0' cellspacing='0' border='0' style='margin:10px auto;border-radius:6px;overflow:hidden;box-shadow:0 1px 4px rgba(0,0,0,0.08);'>
                        <tr>
                            <td style='background:#007acc;padding:22px 38px 18px 38px;'>
                                <p style='margin:0;font-size:22px;font-weight:300;color:#ffffff;letter-spacing:1px;'>LRGT</p>
                            </td>
                        </tr>
                        <tr>
                            <td style='background:#ffffff;padding:28px 38px 16px 38px;color:#353535;font-size:13px;line-height:21px;word-break:break-word;'>
                                {CONTENT}
                            </td>
                        </tr>
                        {SIGNATURE_BLOCK}
                        <tr>
                            <td style='background:#f0f0f0;padding:10px 38px;font-size:10px;color:#999999;font-family:Segoe UI,Helvetica,sans-serif;text-align:center;'>
                                Este correo es generado automáticamente, por favor no responda directamente.
                            </td>
                        </tr>
                    </table>
                </center>
            </body>
            </html>
```
Bloque de firma (`{SIGN}` = firma ya codificada):
```html
<tr>
                        <td style='padding: 0 38px 36px 38px;background:#ffffff;'>
                            <hr style='border:none;border-top:1px solid #e0e0e0;margin:20px 0 16px 0;'/>
                            <p style='margin:0 0 2px 0;font-size:11px;color:#777777;font-family:Segoe UI,Helvetica,sans-serif;'>Atentamente,</p>
                            <p style='margin:4px 0 2px 0;font-size:13px;font-weight:600;color:#222222;font-family:Segoe UI,Helvetica,sans-serif;'>{SIGN}</p>
                        </td>
                    </tr>
```
La sangría puede diferir; el test compara con espacios normalizados (ver Aceptación).

**`MimeMessageFactory`** (constructor y método cambiados)
```csharp
public sealed class MimeMessageFactory(IAttachmentStore store, IReportFileSource reports, IOptions<LayoutOptions> layout)
{
    /// Lanza AttachmentUnavailableException si un adjunto no existe (Disk o Report),
    /// ReportSourceUnavailableException si el origen de reportes no responde.
    public Task<MimeMessage> BuildAsync(EmailMessage email, string fromAddress, string? fromName, TestModeResult routing, CancellationToken ct);
}
```
- Cuerpo: `EmailLayoutRenderer.Render((routing.OriginalRecipientsNote ?? "") + email.Body, email.Layout, email.Signature, layout.Value.DefaultSignature)`.
- Adjunto `Report`: `await using var report = await reports.OpenAsync(attachment.StorageRef, email.SourceApp, ct) ?? throw new AttachmentUnavailableException("Adjunto no disponible")`; se agrega con `attachment.FileName` y `attachment.ContentType` (el del pedido; si no parsea, `report.ContentType`). MimeKit copia el contenido al agregar (igual que `Disk`). `ReportFile` no es `IAsyncDisposable`: liberar con `await using var content = report.Content`.
- `Disk` sin cambios. Inline aplica igual a `Report`.

## ⚠️ Impacto
- **Cambio de comportamiento:** todo correo con `Layout = Corporativo` (el default desde ES-3) sale ahora con el diseño. Los que ya están en cola también, porque el diseño se aplica al enviar, no al encolar.
- **Sin heurística "ya es HTML completo":** `MailConfig` no envuelve si el cuerpo contiene `"HTML"` (sensible a mayúsculas). Aquí no se replica: el consumidor elige `layout: "ninguno"`. Anotar en ES-13 (migración de consumidores): quien hoy manda un documento HTML completo debe pasar `ninguno`.
- **Firma codificada:** `MailConfig` la inserta sin codificar. Una firma con HTML (p. ej. `<br/>`) se verá como texto. Aceptado por seguridad.
- **Pertenencia del reporte:** el stub la cumple con una subcarpeta por app; la implementación real la validará contra `csd-reports` (la interfaz ya recibe `sourceApp`).
- **Deuda:** `IReportFileSource` real (HTTP a `csd-reports`) cuando exista ese servicio.
- **Diseño sujeto a revisión visual:** el usuario lo revisará con la skill de diseño (impeccable). Si cambia el HTML, se actualiza `EmailLayoutRenderer` y el fixture `bodymail-legacy.html` en otro issue.
- `Body` se sigue guardando sin diseño; `GET` no cambia. No hay cambios de BD.

## Restricciones
- No cruzar capas: `Sending/` usa `Storage/`, `Domain/`, `Data/`; no `Emails/`, `Controllers/` ni `Http/`. `Storage/` no usa `Sending/`.
- No tocar `TemplateRenderer`, `EmailService` ni el contrato de `/v1/emails`.
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias; `dotnet test` en verde con 0 omitidos; `dotnet ef migrations has-pending-model-changes --project Mail.Api` sin cambios.
- [ ] `EmailLayoutRendererTests`:
  - `Corporativo` con `<p>Contenido</p>` y firma `null` = `Fixtures/bodymail-legacy.html` comparando con espacios en blanco normalizados (colapsar `\s+` a un espacio y `Trim`);
  - `Ninguno` → contenido idéntico;
  - firma `"Ventas"` → contiene `>Ventas</p>` y "Atentamente,";
  - firma `""` y `"-"` → sin "Atentamente,";
  - firma `"<b>x</b>"` → contiene `&lt;b&gt;x&lt;/b&gt;`, no `<b>x</b>`;
  - firma `null` con `defaultSignature = "Contabilidad"` → contiene `>Contabilidad</p>`.
- [ ] `MimeMessageFactoryTests`:
  - el `HtmlBody` de un correo `Corporativo` contiene "LRGT" y el contenido; con modo prueba, la nota "CORREO DE PRUEBA" aparece **después** de "LRGT" y antes del contenido;
  - `Report` encontrado (fake) → adjunto con el nombre del pedido y el contenido del fake;
  - `Report` inexistente → `AttachmentUnavailableException`;
  - `Report` con origen caído → `ReportSourceUnavailableException`.
- [ ] `SmtpErrorClassifierTests`: `ReportSourceUnavailableException` → `ATTACHMENT_UNAVAILABLE`, transitorio.
- [ ] `EmailDispatcherTests` (LocalDB): reporte encontrado → `Sent`; inexistente → `Failed` `ATTACHMENT_UNAVAILABLE`; origen caído → `Queued` con `ATTACHMENT_UNAVAILABLE` y reintento programado.
- [ ] `FolderReportFileSource`: `StubPath` vacío → null; archivo presente → contenido; `renderId` con `..` → null; reporte en la subcarpeta de otra app → null; `sourceApp` = `..` → null. (Tests en `MimeMessageFactoryTests` o en un archivo propio dentro de `Mail.Test/Sending/` si queda más claro; agregarlo a la tabla si se crea).
- [ ] Manual (la sesión principal arma `docs/pruebas-manuales/ES-5.md` con estos casos; el agente no lo crea):
  - correo sin `layout` → llega con barra azul "LRGT", firma "Departamento de Sistemas" y pie; con `layout: "ninguno"` → sin diseño;
  - `signature: "Ventas"` → firma "Ventas"; `signature: ""` → sin firma;
  - PDF en `Reports:StubPath` + `renderId` con ese nombre → llega adjunto; `renderId` inexistente → `Failed` `ATTACHMENT_UNAVAILABLE`;
  - imagen inline (`inline: true`, `contentId: "logo"`) y `<img src="cid:logo">` en el cuerpo → la imagen se ve en Outlook.

## Links
- [[SPRINT-01]]
- [[ES-4]] ← relacionado con
- [[ES-3]] ← plantillas y adjuntos en disco (ya hechos)
