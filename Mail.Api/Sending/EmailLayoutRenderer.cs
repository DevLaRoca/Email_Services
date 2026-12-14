using System.Text.Encodings.Web;
using Mail.Api.Domain;

namespace Mail.Api.Sending;

public sealed class LayoutOptions
{
    /// Firma cuando el pedido no trae `signature`.
    public string DefaultSignature { get; set; } = "Departamento de Sistemas";
}

public static class EmailLayoutRenderer
{
    /// Layout Ninguno → content sin cambios. Corporativo → content dentro del diseño.
    public static string Render(string content, EmailLayout layout, string? signature, string defaultSignature)
    {
        if (layout == EmailLayout.Ninguno)
        {
            return content;
        }

        var text = signature ?? defaultSignature;
        var signatureBlock = text.Trim().Length <= 1
            ? ""
            : $$"""
                <tr>
                                        <td style='padding: 0 38px 36px 38px;background:#ffffff;'>
                                            <hr style='border:none;border-top:1px solid #e0e0e0;margin:20px 0 16px 0;'/>
                                            <p style='margin:0 0 2px 0;font-size:11px;color:#777777;font-family:Segoe UI,Helvetica,sans-serif;'>Atentamente,</p>
                                            <p style='margin:4px 0 2px 0;font-size:13px;font-weight:600;color:#222222;font-family:Segoe UI,Helvetica,sans-serif;'>{{HtmlEncoder.Default.Encode(text)}}</p>
                                        </td>
                                    </tr>
                """;

        return $$"""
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
                                            {{content}}
                                        </td>
                                    </tr>
                                    {{signatureBlock}}
                                    <tr>
                                        <td style='background:#f0f0f0;padding:10px 38px;font-size:10px;color:#999999;font-family:Segoe UI,Helvetica,sans-serif;text-align:center;'>
                                            Este correo es generado automáticamente, por favor no responda directamente.
                                        </td>
                                    </tr>
                                </table>
                            </center>
                        </body>
                        </html>
            """;
    }
}
