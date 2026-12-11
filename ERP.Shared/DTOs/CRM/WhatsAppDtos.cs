namespace ERP.Shared.DTOs.CRM;

public class WhatsAppSettingsDto
{
    public bool Configured { get; set; }
    public string PhoneNumberId { get; set; } = string.Empty;
    public string BusinessAccountId { get; set; } = string.Empty;
    public string? DisplayPhoneNumber { get; set; }
    public string VerifyToken { get; set; } = string.Empty;
    public bool AutoCreateLeads { get; set; } = true;
    public bool HasAccessToken { get; set; }
    public bool HasAppSecret { get; set; }
    /// <summary>Paste into Meta's webhook "Callback URL".</summary>
    public string WebhookPath { get; set; } = "/api/crm/whatsapp/webhook";
}

public class UpdateWhatsAppSettingsDto
{
    public string PhoneNumberId { get; set; } = string.Empty;
    public string BusinessAccountId { get; set; } = string.Empty;
    public string? DisplayPhoneNumber { get; set; }
    /// <summary>Leave empty to keep the stored token.</summary>
    public string? AccessToken { get; set; }
    /// <summary>Leave empty to keep the stored secret.</summary>
    public string? AppSecret { get; set; }
    /// <summary>Leave empty to keep (or generate) one.</summary>
    public string? VerifyToken { get; set; }
    public bool AutoCreateLeads { get; set; } = true;
}

public class WhatsAppMessageDto
{
    public Guid Id { get; set; }
    public string? WaMessageId { get; set; }
    public string Direction { get; set; } = string.Empty;
    public string ContactPhone { get; set; } = string.Empty;
    public string? ContactName { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? ContactId { get; set; }
    public string MessageType { get; set; } = string.Empty;
    public string? Body { get; set; }
    public string? TemplateName { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Error { get; set; }
    public DateTime SentAt { get; set; }
}

public class WhatsAppConversationDto
{
    public string ContactPhone { get; set; } = string.Empty;
    public string? ContactName { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? CustomerId { get; set; }
    public string? LastBody { get; set; }
    public string LastDirection { get; set; } = string.Empty;
    public DateTime LastAt { get; set; }
    /// <summary>Free text is allowed only within 24h of the customer's last message; otherwise use a template.</summary>
    public bool CanReplyFreely { get; set; }
    public int MessageCount { get; set; }
}

public class SendWhatsAppTextDto
{
    public string To { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public Guid? LeadId { get; set; }
}

public class SendWhatsAppTemplateDto
{
    public string To { get; set; } = string.Empty;
    public string TemplateName { get; set; } = string.Empty;
    public string Language { get; set; } = "en_US";
    /// <summary>Values for {{1}}, {{2}}, ... in the template body.</summary>
    public List<string> BodyParameters { get; set; } = new();
    public Guid? LeadId { get; set; }
}

public class WhatsAppTemplateDto
{
    public string Name { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? BodyText { get; set; }
    public int ParameterCount { get; set; }
}
