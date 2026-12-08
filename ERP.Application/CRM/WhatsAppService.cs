using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ERP.Domain.CRM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Numbering;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.CRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Application.CRM;

public interface IWhatsAppService
{
    Task<WhatsAppSettingsDto> GetSettingsAsync(Guid tenantId);
    Task<WhatsAppSettingsDto> SaveSettingsAsync(UpdateWhatsAppSettingsDto dto, Guid tenantId, Guid userId);
    Task<IReadOnlyList<WhatsAppConversationDto>> GetConversationsAsync(Guid tenantId);
    Task<IReadOnlyList<WhatsAppMessageDto>> GetMessagesAsync(Guid tenantId, string? phone, Guid? leadId);
    Task<WhatsAppMessageDto> SendTextAsync(SendWhatsAppTextDto dto, Guid tenantId, Guid userId);
    Task<WhatsAppMessageDto> SendTemplateAsync(SendWhatsAppTemplateDto dto, Guid tenantId, Guid userId);
    Task<IReadOnlyList<WhatsAppTemplateDto>> GetTemplatesAsync(Guid tenantId);

    /// <summary>Meta's GET verification: returns the tenant whose verify token matches, or null.</summary>
    Task<bool> VerifyWebhookAsync(string? mode, string? verifyToken);
    /// <summary>Finds the tenant a webhook body belongs to (by phone_number_id) and checks its signature.</summary>
    Task<Guid?> AuthenticateWebhookAsync(string rawBody, string? signatureHeader);
    /// <summary>Stores inbound messages and status updates from a webhook body already authenticated for this tenant.</summary>
    Task ProcessWebhookAsync(string rawBody, Guid tenantId);
}

public sealed class WhatsAppService : IWhatsAppService
{
    public const string HttpClientName = "whatsapp";
    private const string GraphBase = "https://graph.facebook.com/v21.0/";
    private static readonly TimeSpan CustomerServiceWindow = TimeSpan.FromHours(24);

    private readonly ERPDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<WhatsAppService> _logger;

    public WhatsAppService(ERPDbContext db, ISecretProtector protector, IHttpClientFactory http, ILogger<WhatsAppService> logger)
    {
        _db = db;
        _protector = protector;
        _http = http;
        _logger = logger;
    }

    // ---------- settings ----------

    public async Task<WhatsAppSettingsDto> GetSettingsAsync(Guid tenantId)
    {
        var account = await _db.WhatsAppAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.TenantId == tenantId);
        return ToDto(account);
    }

    public async Task<WhatsAppSettingsDto> SaveSettingsAsync(UpdateWhatsAppSettingsDto dto, Guid tenantId, Guid userId)
    {
        var phoneNumberId = dto.PhoneNumberId?.Trim() ?? "";
        var wabaId = dto.BusinessAccountId?.Trim() ?? "";
        if (!Regex.IsMatch(phoneNumberId, @"^\d{5,30}$")) throw new ValidationException("Phone number ID must be the numeric ID from Meta's WhatsApp API setup page.");
        if (!Regex.IsMatch(wabaId, @"^\d{5,30}$")) throw new ValidationException("WhatsApp Business Account ID must be the numeric ID from Meta's WhatsApp API setup page.");

        if (await _db.WhatsAppAccounts.AnyAsync(a => a.PhoneNumberId == phoneNumberId && a.TenantId != tenantId))
            throw new ValidationException("This WhatsApp number is already connected to another organization.");

        var account = await _db.WhatsAppAccounts.FirstOrDefaultAsync(a => a.TenantId == tenantId);
        if (account == null)
        {
            account = new WhatsAppAccount { TenantId = tenantId, CreatedBy = userId.ToString() };
            _db.WhatsAppAccounts.Add(account);
        }
        else
        {
            account.UpdatedAt = DateTime.UtcNow;
            account.UpdatedBy = userId.ToString();
        }

        account.PhoneNumberId = phoneNumberId;
        account.BusinessAccountId = wabaId;
        account.DisplayPhoneNumber = string.IsNullOrWhiteSpace(dto.DisplayPhoneNumber) ? null : dto.DisplayPhoneNumber.Trim();
        account.AutoCreateLeads = dto.AutoCreateLeads;
        if (!string.IsNullOrWhiteSpace(dto.AccessToken)) account.AccessTokenProtected = _protector.Protect(dto.AccessToken.Trim());
        if (!string.IsNullOrWhiteSpace(dto.AppSecret)) account.AppSecretProtected = _protector.Protect(dto.AppSecret.Trim());
        if (!string.IsNullOrWhiteSpace(dto.VerifyToken)) account.VerifyToken = dto.VerifyToken.Trim();
        if (string.IsNullOrEmpty(account.VerifyToken)) account.VerifyToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        if (await _db.WhatsAppAccounts.AnyAsync(a => a.VerifyToken == account.VerifyToken && a.TenantId != tenantId))
            throw new ValidationException("Choose a different verify token.");

        await _db.SaveChangesAsync();
        return ToDto(account);
    }

    private static WhatsAppSettingsDto ToDto(WhatsAppAccount? a) => a == null
        ? new WhatsAppSettingsDto()
        : new WhatsAppSettingsDto
        {
            Configured = !string.IsNullOrEmpty(a.AccessTokenProtected),
            PhoneNumberId = a.PhoneNumberId,
            BusinessAccountId = a.BusinessAccountId,
            DisplayPhoneNumber = a.DisplayPhoneNumber,
            VerifyToken = a.VerifyToken,
            AutoCreateLeads = a.AutoCreateLeads,
            HasAccessToken = !string.IsNullOrEmpty(a.AccessTokenProtected),
            HasAppSecret = !string.IsNullOrEmpty(a.AppSecretProtected),
        };

    // ---------- inbox ----------

    public async Task<IReadOnlyList<WhatsAppConversationDto>> GetConversationsAsync(Guid tenantId)
    {
        var rows = await _db.WhatsAppMessages.AsNoTracking()
            .Where(m => m.TenantId == tenantId)
            .OrderByDescending(m => m.SentAt)
            .Take(5000)
            .ToListAsync();
        var now = DateTime.UtcNow;
        return rows.GroupBy(m => m.ContactPhone)
            .Select(g =>
            {
                var last = g.First();
                var lastIn = g.FirstOrDefault(m => m.Direction == "In");
                return new WhatsAppConversationDto
                {
                    ContactPhone = g.Key,
                    ContactName = g.Select(m => m.ContactName).FirstOrDefault(n => !string.IsNullOrEmpty(n)),
                    LeadId = g.Select(m => m.LeadId).FirstOrDefault(id => id != null),
                    CustomerId = g.Select(m => m.CustomerId).FirstOrDefault(id => id != null),
                    LastBody = last.Body ?? (last.TemplateName != null ? $"[template] {last.TemplateName}" : $"[{last.MessageType}]"),
                    LastDirection = last.Direction,
                    LastAt = last.SentAt,
                    CanReplyFreely = lastIn != null && now - lastIn.SentAt < CustomerServiceWindow,
                    MessageCount = g.Count(),
                };
            })
            .OrderByDescending(c => c.LastAt)
            .ToList();
    }

    public async Task<IReadOnlyList<WhatsAppMessageDto>> GetMessagesAsync(Guid tenantId, string? phone, Guid? leadId)
    {
        var query = _db.WhatsAppMessages.AsNoTracking().Where(m => m.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var digits = Digits(phone);
            query = query.Where(m => m.ContactPhone == digits);
        }
        else if (leadId is Guid id)
        {
            var lead = await _db.Leads.AsNoTracking().Where(l => l.TenantId == tenantId && l.Id == id).Select(l => l.Phone).FirstOrDefaultAsync();
            var digits = Digits(lead);
            query = query.Where(m => m.LeadId == id || (digits != "" && m.ContactPhone == digits));
        }
        else throw new ValidationException("Give a phone number or a lead.");

        var rows = await query.OrderBy(m => m.SentAt).Take(1000).ToListAsync();
        return rows.Select(ToDto).ToList();
    }

    private static WhatsAppMessageDto ToDto(WhatsAppMessage m) => new()
    {
        Id = m.Id, WaMessageId = m.WaMessageId, Direction = m.Direction, ContactPhone = m.ContactPhone,
        ContactName = m.ContactName, LeadId = m.LeadId, CustomerId = m.CustomerId, ContactId = m.ContactId,
        MessageType = m.MessageType, Body = m.Body, TemplateName = m.TemplateName, Status = m.Status,
        Error = m.Error, SentAt = m.SentAt,
    };

    // ---------- sending ----------

    public async Task<WhatsAppMessageDto> SendTextAsync(SendWhatsAppTextDto dto, Guid tenantId, Guid userId)
    {
        var to = RequirePhone(dto.To);
        if (string.IsNullOrWhiteSpace(dto.Body)) throw new ValidationException("Message text is required.");
        if (dto.Body.Length > 4096) throw new ValidationException("WhatsApp messages are limited to 4096 characters.");

        var lastIn = await _db.WhatsAppMessages.Where(m => m.TenantId == tenantId && m.ContactPhone == to && m.Direction == "In")
            .OrderByDescending(m => m.SentAt).Select(m => (DateTime?)m.SentAt).FirstOrDefaultAsync();
        if (lastIn == null || DateTime.UtcNow - lastIn.Value >= CustomerServiceWindow)
            throw new ValidationException("This person hasn't messaged you in the last 24 hours, so WhatsApp only allows an approved template. Send a template instead.");

        var payload = new { messaging_product = "whatsapp", recipient_type = "individual", to, type = "text", text = new { preview_url = false, body = dto.Body } };
        return await SendAsync(tenantId, userId, to, dto.LeadId, payload, "text", dto.Body, null);
    }

    public async Task<WhatsAppMessageDto> SendTemplateAsync(SendWhatsAppTemplateDto dto, Guid tenantId, Guid userId)
    {
        var to = RequirePhone(dto.To);
        if (string.IsNullOrWhiteSpace(dto.TemplateName)) throw new ValidationException("Choose a template.");
        var language = string.IsNullOrWhiteSpace(dto.Language) ? "en_US" : dto.Language.Trim();
        var parameters = dto.BodyParameters ?? new List<string>();

        object template = parameters.Count == 0
            ? new { name = dto.TemplateName.Trim(), language = new { code = language } }
            : new
            {
                name = dto.TemplateName.Trim(),
                language = new { code = language },
                components = new object[]
                {
                    new { type = "body", parameters = parameters.Select(p => new { type = "text", text = p ?? "" }).ToArray() }
                }
            };
        var payload = new { messaging_product = "whatsapp", to, type = "template", template };
        var summary = parameters.Count == 0 ? null : string.Join(" | ", parameters);
        return await SendAsync(tenantId, userId, to, dto.LeadId, payload, "template", summary, dto.TemplateName.Trim());
    }

    private async Task<WhatsAppMessageDto> SendAsync(Guid tenantId, Guid userId, string to, Guid? leadId, object payload, string type, string? body, string? templateName)
    {
        var account = await RequireAccountAsync(tenantId);
        var links = await FindPartiesAsync(tenantId, to);

        var message = new WhatsAppMessage
        {
            TenantId = tenantId,
            Direction = "Out",
            ContactPhone = to,
            ContactName = links.Name,
            LeadId = leadId ?? links.LeadId,
            CustomerId = links.CustomerId,
            ContactId = links.ContactId,
            MessageType = type,
            Body = body,
            TemplateName = templateName,
            SentAt = DateTime.UtcNow,
            SentByUserId = userId,
            CreatedBy = userId.ToString(),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{GraphBase}{account.PhoneNumberId}/messages")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(account));
        using var response = await _http.CreateClient(HttpClientName).SendAsync(request);
        var json = await response.Content.ReadAsStringAsync();

        if (response.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(json);
            message.WaMessageId = doc.RootElement.GetProperty("messages")[0].GetProperty("id").GetString();
            message.Status = "sent";
        }
        else
        {
            message.Status = "failed";
            message.Error = MetaError(json);
        }

        _db.WhatsAppMessages.Add(message);
        await _db.SaveChangesAsync();

        if (message.Status == "failed")
            throw new ValidationException($"WhatsApp refused the message: {message.Error}");
        return ToDto(message);
    }

    public async Task<IReadOnlyList<WhatsAppTemplateDto>> GetTemplatesAsync(Guid tenantId)
    {
        var account = await RequireAccountAsync(tenantId);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{GraphBase}{account.BusinessAccountId}/message_templates?fields=name,language,status,category,components&limit=200");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(account));
        using var response = await _http.CreateClient(HttpClientName).SendAsync(request);
        var json = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new ValidationException($"Could not load templates from WhatsApp: {MetaError(json)}");

        using var doc = JsonDocument.Parse(json);
        var list = new List<WhatsAppTemplateDto>();
        foreach (var t in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            string? bodyText = null;
            if (t.TryGetProperty("components", out var components))
                foreach (var c in components.EnumerateArray())
                    if (c.TryGetProperty("type", out var ct) && ct.GetString() == "BODY" && c.TryGetProperty("text", out var tx))
                        bodyText = tx.GetString();
            list.Add(new WhatsAppTemplateDto
            {
                Name = Str(t, "name"), Language = Str(t, "language"), Status = Str(t, "status"), Category = Str(t, "category"),
                BodyText = bodyText,
                ParameterCount = bodyText == null ? 0 : Regex.Matches(bodyText, @"\{\{\s*\d+\s*\}\}").Select(m => m.Value).Distinct().Count(),
            });
        }
        return list;
    }

    // ---------- webhook ----------

    public async Task<bool> VerifyWebhookAsync(string? mode, string? verifyToken)
    {
        if (mode != "subscribe" || string.IsNullOrEmpty(verifyToken)) return false;
        return await _db.WhatsAppAccounts.AnyAsync(a => a.VerifyToken == verifyToken && a.IsActive);
    }

    public async Task<Guid?> AuthenticateWebhookAsync(string rawBody, string? signatureHeader)
    {
        string? phoneNumberId;
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            phoneNumberId = doc.RootElement.GetProperty("entry").EnumerateArray()
                .SelectMany(e => e.GetProperty("changes").EnumerateArray())
                .Select(c => c.GetProperty("value").TryGetProperty("metadata", out var md) ? md.GetProperty("phone_number_id").GetString() : null)
                .FirstOrDefault(id => id != null);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
        if (phoneNumberId == null) return null;

        var account = await _db.WhatsAppAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PhoneNumberId == phoneNumberId && a.IsActive);
        if (account == null)
        {
            _logger.LogWarning("WhatsApp webhook for unknown phone number id {PhoneNumberId}", phoneNumberId);
            return null;
        }
        if (string.IsNullOrEmpty(account.AppSecretProtected))
        {
            _logger.LogWarning("WhatsApp webhook rejected: tenant {TenantId} has no app secret set", account.TenantId);
            return null;
        }

        if (signatureHeader == null || !signatureHeader.StartsWith("sha256=", StringComparison.Ordinal)) return null;
        var secret = _protector.Unprotect(account.AppSecretProtected);
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(rawBody));
        byte[] given;
        try { given = Convert.FromHexString(signatureHeader["sha256=".Length..]); }
        catch (FormatException) { return null; }
        return CryptographicOperations.FixedTimeEquals(expected, given) ? account.TenantId : null;
    }

    public async Task ProcessWebhookAsync(string rawBody, Guid tenantId)
    {
        var account = await _db.WhatsAppAccounts.AsNoTracking().FirstAsync(a => a.TenantId == tenantId);
        using var doc = JsonDocument.Parse(rawBody);

        foreach (var entry in doc.RootElement.GetProperty("entry").EnumerateArray())
        foreach (var change in entry.GetProperty("changes").EnumerateArray())
        {
            if (!change.TryGetProperty("value", out var value)) continue;

            var names = new Dictionary<string, string>();
            if (value.TryGetProperty("contacts", out var contacts))
                foreach (var c in contacts.EnumerateArray())
                    if (c.TryGetProperty("wa_id", out var w) && c.TryGetProperty("profile", out var p) && p.TryGetProperty("name", out var n))
                        names[w.GetString() ?? ""] = n.GetString() ?? "";

            if (value.TryGetProperty("messages", out var messages))
                foreach (var m in messages.EnumerateArray())
                    await StoreInboundAsync(m, names, account, tenantId);

            if (value.TryGetProperty("statuses", out var statuses))
                foreach (var s in statuses.EnumerateArray())
                    await ApplyStatusAsync(s, tenantId);
        }
        await _db.SaveChangesAsync();
    }

    private async Task StoreInboundAsync(JsonElement m, Dictionary<string, string> names, WhatsAppAccount account, Guid tenantId)
    {
        var waId = Str(m, "id");
        if (waId != "" && (await _db.WhatsAppMessages.AnyAsync(x => x.TenantId == tenantId && x.WaMessageId == waId)
                           || _db.WhatsAppMessages.Local.Any(x => x.WaMessageId == waId)))
            return; // Meta retries deliveries; store each message once.

        var from = Digits(Str(m, "from"));
        var type = Str(m, "type");
        names.TryGetValue(from, out var profileName);

        var sentAt = long.TryParse(Str(m, "timestamp"), out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime : DateTime.UtcNow;
        var links = await FindPartiesAsync(tenantId, from);
        var leadId = links.LeadId;

        if (leadId == null && links.CustomerId == null && links.ContactId == null && account.AutoCreateLeads)
            leadId = await CreateLeadAsync(tenantId, from, profileName, sentAt);

        _db.WhatsAppMessages.Add(new WhatsAppMessage
        {
            TenantId = tenantId,
            WaMessageId = waId == "" ? null : waId,
            Direction = "In",
            ContactPhone = from,
            ContactName = string.IsNullOrEmpty(profileName) ? links.Name : profileName,
            LeadId = leadId,
            CustomerId = links.CustomerId,
            ContactId = links.ContactId,
            MessageType = type == "" ? "unknown" : type,
            Body = InboundBody(m, type),
            Status = "received",
            SentAt = sentAt,
            CreatedBy = "whatsapp",
        });

        if (leadId is Guid id)
        {
            var lead = await _db.Leads.FirstOrDefaultAsync(l => l.Id == id && l.TenantId == tenantId);
            if (lead != null && (lead.LastContactDate == null || lead.LastContactDate < sentAt)) lead.LastContactDate = sentAt;
        }
    }

    private static string? InboundBody(JsonElement m, string type)
    {
        string? Sub(string obj, string prop) => m.TryGetProperty(obj, out var o) && o.TryGetProperty(prop, out var v) ? v.GetString() : null;
        return type switch
        {
            "text" => Sub("text", "body"),
            "button" => Sub("button", "text"),
            "interactive" => m.TryGetProperty("interactive", out var i)
                ? (i.TryGetProperty("button_reply", out var br) ? Str(br, "title") : i.TryGetProperty("list_reply", out var lr) ? Str(lr, "title") : null)
                : null,
            "image" or "video" or "document" => Sub(type, "caption") ?? $"[{type}]",
            "location" => m.TryGetProperty("location", out var loc) ? $"[location] {Str(loc, "latitude")},{Str(loc, "longitude")}" : "[location]",
            _ => $"[{type}]",
        };
    }

    private async Task ApplyStatusAsync(JsonElement s, Guid tenantId)
    {
        var id = Str(s, "id");
        var status = Str(s, "status");
        if (id == "" || status == "") return;
        var message = await _db.WhatsAppMessages.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.WaMessageId == id);
        if (message == null) return;

        // Statuses can arrive out of order; never step back (read → delivered).
        if (Rank(status) <= Rank(message.Status) && status != "failed") return;
        message.Status = status;
        message.UpdatedAt = DateTime.UtcNow;
        if (status == "failed" && s.TryGetProperty("errors", out var errs) && errs.GetArrayLength() > 0)
            message.Error = Str(errs[0], "title") is { Length: > 0 } t ? t : Str(errs[0], "message");
    }

    private static int Rank(string status) => status switch { "sent" => 1, "delivered" => 2, "read" => 3, _ => 0 };

    private async Task<Guid> CreateLeadAsync(Guid tenantId, string phone, string? name, DateTime at)
    {
        var parts = (string.IsNullOrWhiteSpace(name) ? "WhatsApp " + phone : name.Trim()).Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var lead = new Lead
        {
            TenantId = tenantId,
            LeadCode = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "crm.lead", DateTime.UtcNow),
            FirstName = parts[0],
            LastName = parts.Length > 1 ? parts[1] : "",
            Phone = "+" + phone,
            LeadSource = "WhatsApp",
            Source = "WhatsApp",
            Status = "New",
            Priority = "Medium",
            LastContactDate = at,
            Notes = "Created automatically from an incoming WhatsApp message.",
            CreatedBy = "whatsapp",
        };
        _db.Leads.Add(lead);
        return lead.Id;
    }

    // ---------- helpers ----------

    private sealed record Parties(Guid? LeadId, Guid? CustomerId, Guid? ContactId, string? Name);

    /// <summary>Matches a number to an existing lead / customer / contact. Stored phones are free text, so compare on the last 9+ digits.</summary>
    private async Task<Parties> FindPartiesAsync(Guid tenantId, string digits)
    {
        if (digits.Length < 7) return new Parties(null, null, null, null);
        var tail = digits.Length > 10 ? digits[^10..] : digits;
        bool Match(string? p) { var d = Digits(p); return d.Length >= 7 && (d == digits || d.EndsWith(tail) || digits.EndsWith(d)); }

        var leads = await _db.Leads.AsNoTracking().Where(l => l.TenantId == tenantId && l.Phone != null && l.IsActive)
            .Select(l => new { l.Id, l.Phone, l.FirstName, l.LastName, l.Status }).ToListAsync();
        var lead = leads.Where(l => Match(l.Phone)).OrderBy(l => l.Status == "Lost" || l.Status == "Converted" ? 1 : 0).FirstOrDefault();

        var customers = await _db.Customers.AsNoTracking().Where(c => c.TenantId == tenantId && (c.Phone != null || c.Phone2 != null))
            .Select(c => new { c.Id, c.Phone, c.Phone2 }).ToListAsync();
        var customer = customers.FirstOrDefault(c => Match(c.Phone) || Match(c.Phone2));

        var contactRows = await _db.Contacts.AsNoTracking().Where(c => c.TenantId == tenantId && c.Phone != null)
            .Select(c => new { c.Id, c.Phone }).ToListAsync();
        var contact = contactRows.FirstOrDefault(c => Match(c.Phone));

        var name = lead == null ? null : $"{lead.FirstName} {lead.LastName}".Trim();
        return new Parties(lead?.Id, customer?.Id, contact?.Id, name);
    }

    private async Task<WhatsAppAccount> RequireAccountAsync(Guid tenantId)
    {
        var account = await _db.WhatsAppAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.TenantId == tenantId && a.IsActive);
        if (account == null || string.IsNullOrEmpty(account.AccessTokenProtected))
            throw new ValidationException("WhatsApp is not connected. Add the phone number ID and access token in CRM → WhatsApp settings.");
        return account;
    }

    private string Token(WhatsAppAccount account) => _protector.Unprotect(account.AccessTokenProtected!);

    private static string RequirePhone(string? input)
    {
        var digits = Digits(input);
        if (digits.Length < 8 || digits.Length > 15)
            throw new ValidationException("Enter the number in international format with country code, e.g. +92 300 1234567.");
        return digits;
    }

    internal static string Digits(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var d = new string(s.Where(char.IsAsciiDigit).ToArray());
        return d.StartsWith("00") ? d[2..] : d;
    }

    private static string Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";

    private static string MetaError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                var msg = Str(err, "message");
                if (err.TryGetProperty("error_data", out var data) && Str(data, "details") is { Length: > 0 } details) msg += $" ({details})";
                return msg;
            }
        }
        catch (JsonException) { }
        return json.Length > 300 ? json[..300] : json;
    }
}
