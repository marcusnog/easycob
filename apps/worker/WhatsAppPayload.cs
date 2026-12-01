using EasyCob.Core.Modules.Messaging;

namespace EasyCob.Worker;

/// <summary>Corpo da chamada de envio de template da WhatsApp Cloud API (MSG-015).</summary>
public static class WhatsAppPayload
{
    public static object Build(string recipient, MessageTemplate template, IReadOnlyList<string> parameters)
    {
        var language = new { code = template.Language };
        // Template sem campos segue sem "components", como antes da personalização.
        object templateBody = parameters.Count == 0
            ? new { name = template.MetaTemplateId, language }
            : new
            {
                name = template.MetaTemplateId,
                language,
                components = new[]
                {
                    new
                    {
                        type = "body",
                        parameters = parameters.Select(text => new { type = "text", text }).ToArray()
                    }
                }
            };
        return new
        {
            messaging_product = "whatsapp",
            to = recipient,
            type = "template",
            template = templateBody
        };
    }
}
