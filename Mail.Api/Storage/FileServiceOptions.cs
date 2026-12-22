using Microsoft.Extensions.Options;

namespace Mail.Api.Storage;

public sealed class FileServiceOptions
{
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public int AccessTimeoutSeconds { get; set; } = 10;
    public int DownloadTimeoutSeconds { get; set; } = 60;
    public int UploadTimeoutSeconds { get; set; } = 60;
    public int MaxUploadMB { get; set; } = 10;
    public TimeSpan RetryWindowMargin { get; set; } = TimeSpan.FromHours(1);
}

public sealed class FileServiceOptionsValidator(IHostEnvironment environment) : IValidateOptions<FileServiceOptions>
{
    public ValidateOptionsResult Validate(string? name, FileServiceOptions options)
    {
        if (options.MaxUploadMB is < 1 or > 25)
        {
            return ValidateOptionsResult.Fail("FileService:MaxUploadMB debe estar entre 1 y 25");
        }

        if (!environment.IsProduction())
        {
            return ValidateOptionsResult.Success;
        }

        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return ValidateOptionsResult.Fail("FileService:BaseUrl es obligatoria en Production y debe ser una URI absoluta http/https");
        }

        return string.IsNullOrWhiteSpace(options.ApiKey)
            ? ValidateOptionsResult.Fail("FileService:ApiKey es obligatoria en Production")
            : ValidateOptionsResult.Success;
    }
}
