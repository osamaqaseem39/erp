using ERP.Domain;

namespace ERP.Domain.CRM;

/// <summary>A tenant's connection to the WhatsApp Business Cloud API (one number per tenant).</summary>
public class WhatsAppAccount : BaseEntity
{
    /// <summary>Meta "Phone number ID". Inbound webhooks are routed to the tenant by this value.</summary>
    public string PhoneNumberId { get; set; } = string.Empty;
    /// <summary>WhatsApp Business Account ID, used to list message templates.</summary>
    public string BusinessAccountId { get; set; } = string.Empty;
    public string? DisplayPhoneNumber { get; set; }
    /// <summary>Encrypted with ISecretProtector; never returned by the API.</summary>
    public string? AccessTokenProtected { get; set; }
    /// <summary>Encrypted Meta App Secret, used to check the X-Hub-Signature-256 of webhook calls.</summary>
    public string? AppSecretProtected { get; set; }
    /// <summary>The value typed into Meta's webhook "Verify token" field.</summary>
    public string VerifyToken { get; set; } = string.Empty;
    public bool AutoCreateLeads { get; set; } = true;
}

/// <summary>One WhatsApp message, in or out, linked to the lead / customer / contact with that phone.</summary>
public class WhatsAppMessage : BaseEntity
{
    public string? WaMessageId { get; set; }
    public string Direction { get; set; } = "In"; // In, Out
    /// <summary>The other party's number, digits only in international form (e.g. 923001234567).</summary>
    public string ContactPhone { get; set; } = string.Empty;
    public string? ContactName { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? ContactId { get; set; }
    public string MessageType { get; set; } = "text"; // text, template, image, ...
    public string? Body { get; set; }
    public string? TemplateName { get; set; }
    public string Status { get; set; } = "received"; // received, sent, delivered, read, failed
    public string? Error { get; set; }
    public DateTime SentAt { get; set; } = DateTime.UtcNow;
    public Guid? SentByUserId { get; set; }
}
