using Mail.Api.Data;
using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Mail.Test.Data;

public class MailDbContextModelTests
{
    private static IModel BuildModel()
    {
        var options = new DbContextOptionsBuilder<MailDbContext>()
            .UseSqlServer("Server=.;Database=x")
            .Options;
        using var context = new MailDbContext(options);
        return context.Model;
    }

    [Fact]
    public void Las_seis_entidades_estan_en_el_esquema_mail()
    {
        var model = BuildModel();
        Type[] tipos = [typeof(ApiClient), typeof(EmailTemplate), typeof(EmailMessage), typeof(EmailRecipient), typeof(EmailAttachment), typeof(EmailAttempt)];

        foreach (var tipo in tipos)
        {
            var entity = model.FindEntityType(tipo);
            Assert.NotNull(entity);
            Assert.Equal("mail", entity.GetSchema());
        }
    }

    [Fact]
    public void Idempotencia_es_indice_unico_por_SourceApp_e_IdempotencyKey()
    {
        var entity = BuildModel().FindEntityType(typeof(EmailMessage))!;
        var index = entity.GetIndexes().Single(i => i.GetDatabaseName() == "UQ_EmailMessage_SourceApp_IdempotencyKey");

        Assert.True(index.IsUnique);
        Assert.Equal(["SourceApp", "IdempotencyKey"], index.Properties.Select(p => p.Name));
    }

    [Fact]
    public void Indice_de_cola_es_Status_Priority_NextAttemptAt()
    {
        var entity = BuildModel().FindEntityType(typeof(EmailMessage))!;
        var index = entity.GetIndexes().Single(i => i.GetDatabaseName() == "IX_EmailMessage_Queue");

        Assert.Equal(["Status", "Priority", "NextAttemptAt"], index.Properties.Select(p => p.Name));
    }

    [Fact]
    public void LegacyTemplateId_es_unico_filtrado()
    {
        var entity = BuildModel().FindEntityType(typeof(EmailTemplate))!;
        var index = entity.GetIndexes().Single(i => i.GetDatabaseName() == "UX_EmailTemplate_LegacyTemplateId");

        Assert.True(index.IsUnique);
        Assert.Equal("[LegacyTemplateId] IS NOT NULL", index.GetFilter());
    }

    [Fact]
    public void Layout_Kind_y_StorageKind_se_guardan_en_minusculas_y_Status_como_texto()
    {
        var model = BuildModel();

        var layout = model.FindEntityType(typeof(EmailMessage))!.FindProperty(nameof(EmailMessage.Layout))!.GetTypeMapping().Converter!;
        Assert.Equal("corporativo", layout.ConvertToProvider(EmailLayout.Corporativo));
        Assert.Equal("ninguno", layout.ConvertToProvider(EmailLayout.Ninguno));

        var kind = model.FindEntityType(typeof(EmailRecipient))!.FindProperty(nameof(EmailRecipient.Kind))!.GetTypeMapping().Converter!;
        Assert.Equal("bcc", kind.ConvertToProvider(RecipientKind.Bcc));

        var storage = model.FindEntityType(typeof(EmailAttachment))!.FindProperty(nameof(EmailAttachment.StorageKind))!.GetTypeMapping().Converter!;
        Assert.Equal("disk", storage.ConvertToProvider(AttachmentStorageKind.Disk));
        Assert.Equal("fileservice", storage.ConvertToProvider(AttachmentStorageKind.FileService));

        var status = model.FindEntityType(typeof(EmailMessage))!.FindProperty(nameof(EmailMessage.Status))!.GetTypeMapping().Converter!;
        Assert.Equal("PartiallySent", status.ConvertToProvider(EmailStatus.PartiallySent));
    }

    [Fact]
    public void RowVersion_es_concurrency_token()
    {
        var property = BuildModel().FindEntityType(typeof(EmailMessage))!.FindProperty(nameof(EmailMessage.RowVersion))!;

        Assert.True(property.IsConcurrencyToken);
    }
}
