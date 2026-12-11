using Mail.Api.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();

builder.Services.AddDbContext<MailDbContext>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("Mail"), sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail")));

var app = builder.Build();

app.UseHttpsRedirection();
app.UseAuthorization();

app.MapControllers();

// Salud mínima: el proceso responde. El /health/ready real llega en la Fase 6.
app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" }));

app.Run();

public partial class Program;