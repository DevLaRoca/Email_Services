# Spec — Fase 0: esqueleto del servicio de correo

- **Estado:** ✅ completado 2026-11-30 — todos los ajustes de §6 aplicados y criterios de §9
  verificados (build Release sin advertencias, `dotnet test` 1/1, `GET /health/live` → 200)
- **Plan:** [plan-implementacion-correo.md](../plan-implementacion-correo.md) · Fase 0
- **Referencias:** [servicio-correo.md](../servicio-correo.md), [estándar de servicio](../estandar-servicio.md)

---

## 1. Objetivo

Dejar una solución vacía pero **correcta desde el primer commit**: .NET 10 LTS fijado, estructura de
carpetas, versiones de paquetes centralizadas, reglas de compilación comunes y un proyecto API y uno de
pruebas que compilan y pasan. Las fases siguientes solo agregan código, no reestructuran.

## 2. Fuera de alcance

- Lógica de negocio, modelo de datos, endpoints de `/v1` (Fases 1 a 4).
- Serilog, health checks completos, métricas, autenticación (Fases 2 y 6).
- Proyecto cliente `Mail.Client` (Fase 7). La estructura sí le deja lugar.

## 3. Decisiones

| Decisión | Elección | Motivo |
|---|---|---|
| Versión de .NET | **.NET 10 LTS**, SDK 10 fijado | LTS = 3 años de soporte; .NET 11 es STS. El SDK **también** se fija en 10, no solo el `TargetFramework`, para que todos compilen con las mismas herramientas. |
| Nombres | `Mail.Api`, `Mail.Test`, `Mail.Client` — **sin prefijo `Csd`** | La empresa ya no usa el prefijo `CSD`. |
| Estilo de API | **Controllers** (`[ApiController]`) | Ordena mejor la API a medida que crece (retry, cancel, búsqueda, versionado `/v1`). La diferencia de rendimiento con minimal API es de microsegundos por pedido: irrelevante frente al `INSERT` en SQL Server y al volumen esperado (cientos a pocos miles de correos/día, SLO p95 < 500 ms). |
| Proyectos | Un proyecto API (+ pruebas) | Equipo chico: más proyectos solo suman fricción. Carpetas por responsabilidad (`Controllers/`, `Domain/`, `Data/`, `Sending/`) que se crean en la fase que las usa. Se separa otro proyecto solo si aparece un segundo consumidor del código (p. ej. el cliente comparte DTOs). |

## 4. Requisitos previos

| Requisito | Cómo verificar | Nota |
|---|---|---|
| **SDK .NET 10** (`10.0.404` o superior dentro de 10.0) | `dotnet --list-sdks` muestra `10.0.404` | ✅ Instalado (2026-11-30). Convive con el SDK 11.0.100; `global.json` elige el 10. |
| Runtime ASP.NET Core 10 | `dotnet --list-runtimes` muestra `Microsoft.AspNetCore.App 10.0.x` | Ya instalado (10.0.15); viene con el SDK. |
| Visual Studio 2026 (v18) o `dotnet` CLI | — | Ya en uso. |

## 5. Estructura final

```
Email_Services/                         (raíz del repo)
├─ .gitignore
├─ .gitattributes
├─ .editorconfig
├─ global.json
├─ nuget.config
├─ Directory.Build.props
├─ Directory.Packages.props
├─ Mail.Services.slnx                   (proyectos + archivos raíz en "Elementos de la solución")
├─ docs/
├─ Mail.Api/
│  ├─ Mail.Api.csproj
│  ├─ Program.cs
│  ├─ Controllers/                      (vacía hasta Fase 3)
│  ├─ appsettings.json
│  ├─ appsettings.Development.json
│  └─ Properties/launchSettings.json
└─ Mail.Test/
   ├─ Mail.Test.csproj
   └─ SmokeTests.cs
```

Todos los archivos de configuración van en la **raíz del repo**, junto a la solución: `dotnet` y
`git` los encuentran desde cualquier carpeta, y MSBuild busca los `Directory.*.props` hacia arriba
desde cada `.csproj`. `Mail.Client` (Fase 7) va como carpeta hermana `Mail.Client/`.

## 6. Historial de ajustes

Todos resueltos el 2026-11-30. Se conservan como referencia de errores que pueden repetirse al crear
otros servicios con la misma base.

| # | Problema encontrado | Solución aplicada |
|---|---|---|
| 1 | `Mail.Services.slnx` vacío (`<Solution />`) | Proyectos movidos a la raíz y registrados en la solución |
| 2 | Solo SDK 11 instalado; sin `global.json` | SDK 10.0.404 instalado y fijado en `global.json` (§7.1) |
| 3 | `.gitignore` sin reglas de `appsettings` | Agregadas `appsettings.*.json` / `!appsettings.Development.json` (§7.9) |
| 4 | `Mail.Test` no referenciaba a `Mail.Api` | `ProjectReference` agregado (§7.6) |
| 5 | Sin `Directory.Build.props` / `Directory.Packages.props`; versiones dentro de los `.csproj` | Creados (§7.2, §7.3); `.csproj` sin `Version` ni propiedades repetidas |
| 6 | Pruebas en xUnit v2 (`xunit 2.9.3`) | Migrado a `xunit.v3` (§7.6) |
| 7 | Restos de plantilla: `WeatherForecastController.cs`, `WeatherForecast.cs`, `Mail.Api.http`, `UnitTest1.cs` | Borrados |
| 8 | Sin `/health/live` ni `public partial class Program;` | Agregados (§7.4) |
| 9 | Sin prueba real | `SmokeTests.cs` (§7.7) |
| 10 | Sin `.gitattributes` ni `.editorconfig` | Creados (§7.9) |
| 11 | `NU1105`: `x.y.z` en `Directory.Packages.props` (marcador del spec) | Versiones reales (§7.3) |
| 12 | `NU1507`: dos orígenes NuGet (`nuget.org`, `LRGT`) sin mapeo | `nuget.config` con Package Source Mapping (§7.8) |
| 13 | `dotnet test` falla con SDK 10 + xUnit v3 (VSTest no soportado) | Sección `test` en `global.json` (§7.1) |
| 14 | `CA1707` por guiones bajos en nombres de prueba | Regla desactivada solo en `Mail.Test` (§7.9) |
| 15 | `coverlet.collector` sin efecto con Microsoft Testing Platform | Quitado (§7.3) |

Se mantuvo de lo creado: `net10.0`, `Nullable` e `ImplicitUsings` activos, `appsettings.json` sin
secretos, `launchSettings.json` sin IIS Express, puertos fijos `5031` (http) / `7049` (https) como
puertos oficiales de desarrollo.

## 7. Archivos

### 7.1 `global.json` (raíz del repo)

```json
{
  "sdk": {
    "version": "10.0.404",
    "rollForward": "latestFeature",
    "allowPrerelease": false
  },
  "test": { "runner": "Microsoft.Testing.Platform" }
}
```

- Sin este archivo, `dotnet` siempre elige el SDK más nuevo instalado (el 11), aunque el 10 esté
  instalado.
- `version`: el SDK 10 mínimo que el equipo debe tener (hoy `10.0.404`).
- `latestFeature`: usa el SDK `10.0.x` más nuevo instalado (`10.0.404`, `10.0.5xx`, …) pero **nunca**
  salta al 11. Si falta un SDK 10 suficiente, `dotnet` falla con un mensaje claro en vez de usar el
  11 en silencio.
- ⚠️ No usar `latestPatch` con `10.0.100`: solo acepta la banda `10.0.1xx` y rechaza `10.0.404`.
- `test.runner`: xUnit v3 corre sobre Microsoft Testing Platform; el SDK 10 ya no acepta ejecutarlo
  por VSTest. Sin esta sección, `dotnet test` falla con *"Testing with VSTest target is no longer
  supported by Microsoft.Testing.Platform on .NET 10 SDK and later"*.

### 7.2 `Directory.Build.props` (raíz del repo)

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <AnalysisLevel>latest-recommended</AnalysisLevel>
    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
    <Deterministic>true</Deterministic>

    <!-- Versión del servicio: expuesta luego en logs (ServiceVersion) y en /health/ready -->
    <VersionPrefix>0.1.0</VersionPrefix>
    <Product>Mail.Services</Product>
  </PropertyGroup>
</Project>
```

- `Mail.Client` (Fase 7) sobrescribe `TargetFramework` por `TargetFrameworks` `net48;net10.0`.
- Si `TreatWarningsAsErrors` molesta con algún analizador puntual, se suprime **esa regla** en
  `.editorconfig`, no se apaga la opción.

### 7.3 `Directory.Packages.props` (raíz del repo) — versiones centralizadas

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
    <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
  </PropertyGroup>
  <ItemGroup>
    <!-- Pruebas (Fase 0) -->
    <PackageVersion Include="Microsoft.NET.Test.Sdk" Version="18.12.0" />
    <PackageVersion Include="xunit.v3" Version="4.0.3" />
    <PackageVersion Include="xunit.runner.visualstudio" Version="4.0.1" />
    <PackageVersion Include="Microsoft.AspNetCore.Mvc.Testing" Version="10.0.15" />
  </ItemGroup>
</Project>
```

Versiones verificadas el 2026-11-30 (compila sin advertencias y la prueba de humo pasa con SDK
10.0.404). `Microsoft.AspNetCore.Mvc.Testing` va en la línea 10 (no la 11.0.0), igual al runtime
instalado. `coverlet.collector` **no** se usa: solo funciona con VSTest; la cobertura, si se
necesita, va con `Microsoft.Testing.Extensions.CodeCoverage`.

Reglas:

- **Versiones exactas**, nunca comodines (`10.*`): con comodines, dos compilaciones del mismo commit
  pueden traer paquetes distintos.
- Paquetes `Microsoft.*` / `Microsoft.Extensions.*` / `Microsoft.EntityFrameworkCore.*`: **mayor 10**,
  último parche estable al momento de crear.
- Terceros: última versión estable **compatible con net10.0**, comprobando que no arrastre
  dependencias `Microsoft.Extensions.*` 11. Ejemplo: `Serilog.AspNetCore` debe ser la línea 10.x,
  no la 11.x.
- Nada en prerelease. (Por eso `OpenTelemetry.Exporter.Prometheus.AspNetCore`, que solo existe en
  beta, queda para la decisión pendiente n.º 1 del plan.)
- **Cada paquete se agrega en la fase que lo usa**, no por adelantado:

| Fase | Paquetes |
|---|---|
| 1 | `Microsoft.EntityFrameworkCore.SqlServer`, `Microsoft.EntityFrameworkCore.Design` |
| 2 | `Serilog.AspNetCore`, `Serilog.Sinks.Seq`, `Serilog.Sinks.File`, `Serilog.Enrichers.Environment`, `Microsoft.AspNetCore.OpenApi`, `Microsoft.Extensions.Hosting.WindowsServices` |
| 4 | `MailKit` |
| 6 | `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Instrumentation.AspNetCore` (+ exporter según decisión) |
| 7 | `Microsoft.NETFramework.ReferenceAssemblies`, `Polly.Core` (o `Microsoft.Extensions.Http.Resilience` solo en net10) |
| 8 | `Testcontainers.MsSql` (si se elige sobre LocalDB) |

### 7.4 `Mail.Api/Mail.Api.csproj` y `Program.cs`

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <RootNamespace>Mail.Api</RootNamespace>
    <UserSecretsId>mail-api</UserSecretsId>
  </PropertyGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="Mail.Test" />
  </ItemGroup>
</Project>
```

`TargetFramework`, `Nullable`, etc. vienen de `Directory.Build.props`; no se repiten.

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();

var app = builder.Build();

app.UseHttpsRedirection();
app.UseAuthorization();

app.MapControllers();

// Salud mínima: el proceso responde. El /health/ready real llega en la Fase 6.
app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" }));

app.Run();

public partial class Program; // para WebApplicationFactory<Program> en las pruebas
```

`/health/*` queda fuera de los controllers a propósito: es infraestructura, no parte de la API `/v1`.

### 7.5 `appsettings.json` / `appsettings.Development.json`

- `appsettings.json`: solo valores por defecto seguros, **sin secretos y sin hosts reales** (ya está
  así).
- `appsettings.Development.json`: `Default` en `Debug` para desarrollo local.
- Secretos locales en `dotnet user-secrets`, nunca en estos archivos (estándar §2).

### 7.6 `Mail.Test/Mail.Test.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
    <OutputType>Exe</OutputType> <!-- requerido por xunit.v3 -->
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="xunit.v3" />
    <PackageReference Include="xunit.runner.visualstudio" />
    <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" />
  </ItemGroup>
  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\Mail.Api\Mail.Api.csproj" />
  </ItemGroup>
</Project>
```

Sin `Version` en los `PackageReference`: la versión sale de `Directory.Packages.props`.

### 7.7 `Mail.Test/SmokeTests.cs`

```csharp
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Mail.Test;

public class SmokeTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task HealthLive_Returns200()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
```

### 7.8 `nuget.config` (raíz del repo) — orígenes de paquetes

Las máquinas del equipo tienen dos orígenes (`nuget.org` y el feed interno `LRGT` en Azure
Artifacts). Con versiones centralizadas, NuGet exige indicar de qué origen sale cada paquete; si no,
da `NU1507`, que con `TreatWarningsAsErrors` es error y bloquea la restauración.

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="LRGT" value="https://pkgs.dev.azure.com/LRGT/_packaging/LRGT/nuget/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <!-- Todo lo público sale de nuget.org -->
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
    <!-- Paquetes internos: solo del feed LRGT (evita que uno público homónimo se instale en su lugar) -->
    <packageSource key="LRGT">
      <package pattern="Mail.*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

- `<clear />` hace que el repo no dependa de la configuración NuGet de cada máquina.
- Gana el patrón más específico: `Mail.*` va solo a `LRGT`; todo lo demás, a `nuget.org`.
- Sin credenciales en este archivo: el acceso a `LRGT` usa el NuGet.Config del usuario o el
  Azure Artifacts Credential Provider.
- `Mail.Client` (Fase 7) se publica en `LRGT`. Como `Mail.*` es un nombre genérico, este mapeo es
  lo que impide que un paquete público con el mismo nombre se instale en lugar del interno.

### 7.9 `.gitignore`, `.gitattributes`, `.editorconfig` (raíz del repo)

- `.gitignore`: el de `dotnet new gitignore` (ya cubre `.vs/`, `bin/`, `obj/`, `*.user`), más:

  ```
  appsettings.*.json
  !appsettings.Development.json
  *.pfx
  ```

- `.gitattributes`: `* text=auto` y `*.sh text eol=lf`.
- `.editorconfig`: el de `dotnet new editorconfig`; ahí se suprimen reglas puntuales si hace falta.
  Obligatoria desde ya, al final del archivo:

  ```ini
  # Pruebas: los nombres Metodo_Escenario_Resultado usan guion bajo por convención
  [Mail.Test/**.cs]
  dotnet_diagnostic.CA1707.severity = none
  ```

  Sin esto, `HealthLive_Returns200` da `CA1707` (error por `TreatWarningsAsErrors`).

## 8. Verificación

Para comprobar el esqueleto en cualquier máquina del equipo (desde la raíz del repo):

```powershell
dotnet --version                 # 10.0.404 o 10.0.x mayor, nunca 11
dotnet build -c Release          # 0 errores, 0 advertencias
dotnet test                      # 1/1 correcta
dotnet run --project Mail.Api    # luego abrir http://localhost:5031/health/live → 200
```

## 9. Criterios de aceptación

Verificado el 2026-11-30:

- [x] `dotnet --version` en la raíz del repo muestra `10.0.404` (no 11).
- [x] `Mail.Services.slnx` contiene `Mail.Api` y `Mail.Test`.
- [x] Todos los proyectos apuntan a `net10.0`, heredado de `Directory.Build.props`.
- [x] Ningún `.csproj` tiene `Version` en un `PackageReference`; ninguna versión usa comodín ni
      prerelease.
- [x] Ningún nombre de proyecto, namespace ni paquete usa el prefijo `Csd`.
- [x] `dotnet build -c Release` sin advertencias (con `TreatWarningsAsErrors` activo).
- [x] `dotnet test` pasa (`HealthLive_Returns200`, 1/1).
- [x] `dotnet run` y `GET /health/live` → `200 {"status":"Healthy"}`.
- [x] `git status` después de compilar no muestra `.vs/`, `bin/`, `obj/` ni `*.csproj.user`.
- [x] Ningún archivo versionado contiene hosts, usuarios ni contraseñas reales.
- [ ] Primer commit: solo el esqueleto + `docs/`. **Pendiente** (lo hace el equipo).

## 10. Riesgos y notas

| Riesgo | Mitigación |
|---|---|
| Alguien compila con SDK 11 | `global.json` con `latestFeature` hace fallar la compilación si falta el SDK 10 |
| Otra máquina del equipo no tiene acceso al feed `LRGT` | Hoy no se consume ningún paquete `Mail.*`, así que la restauración no consulta `LRGT`; hará falta acceso recién al consumir `Mail.Client` |
| Visual Studio no muestra las pruebas en el Explorador de pruebas | Requiere VS con soporte de Microsoft Testing Platform (VS 2026 lo trae); `dotnet test` funciona siempre |
| Un paquete de terceros arrastra `Microsoft.Extensions.*` 11 | `CentralPackageTransitivePinningEnabled` + revisar `dotnet list package --include-transitive` al agregar cada paquete |
| `TreatWarningsAsErrors` frena el avance | Suprimir reglas puntuales en `.editorconfig` con comentario del motivo |
| `Mail.Client` choca con un paquete público homónimo | Package Source Mapping (§7.8) |
