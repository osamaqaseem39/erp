using System.Net;
using System.Security.Cryptography;
using System.Text;
using ERP.Application.CRM;
using ERP.Domain.CRM;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.CRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ERP.Tests.Crm;

public class WhatsAppServiceTests
{
    private const string PhoneNumberId = "1607938729071214";
    private const string AppSecret = "app-secret";
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly ERPDbContext _db = new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly FakeHandler _handler = new();

    private WhatsAppService Service() => new(_db, new PlainProtector(), new Factory(_handler), NullLogger<WhatsAppService>.Instance);

    private async Task ConnectAsync(bool autoCreate = true) =>
        await Service().SaveSettingsAsync(new UpdateWhatsAppSettingsDto
        {
            PhoneNumberId = PhoneNumberId, BusinessAccountId = "1861853785148360",
            AccessToken = "token", AppSecret = AppSecret, AutoCreateLeads = autoCreate,
        }, _tenant, Guid.NewGuid());

    private static string Inbound(string from, string id, string text, string name = "Ali Khan", long? ts = null) => $$$"""
        {"object":"whatsapp_business_account","entry":[{"id":"1861853785148360","changes":[{"field":"messages","value":{
          "messaging_product":"whatsapp","metadata":{"display_phone_number":"15551664701","phone_number_id":"{{{PhoneNumberId}}}"},
          "contacts":[{"profile":{"name":"{{{name}}}"},"wa_id":"{{{from}}}"}],
          "messages":[{"from":"{{{from}}}","id":"{{{id}}}","timestamp":"{{{ts ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}}","type":"text","text":{"body":"{{{text}}}"}}]}}]}]}
        """;

    private static string Status(string id, string status) => $$$"""
        {"object":"whatsapp_business_account","entry":[{"id":"x","changes":[{"field":"messages","value":{
          "messaging_product":"whatsapp","metadata":{"phone_number_id":"{{{PhoneNumberId}}}"},
          "statuses":[{"id":"{{{id}}}","status":"{{{status}}}","timestamp":"1","recipient_id":"923001234567"}]}}]}]}
        """;

    private static string Sign(string body, string secret = AppSecret) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    [Fact]
    public async Task Webhook_with_valid_signature_resolves_tenant_and_bad_signature_is_rejected()
    {
        await ConnectAsync();
        var body = Inbound("923001234567", "wamid.1", "hi");

        Assert.Equal(_tenant, await Service().AuthenticateWebhookAsync(body, Sign(body)));
        Assert.Null(await Service().AuthenticateWebhookAsync(body, Sign(body, "wrong")));
        Assert.Null(await Service().AuthenticateWebhookAsync(body, null));
        Assert.Null(await Service().AuthenticateWebhookAsync(body.Replace(PhoneNumberId, "999999"), Sign(body)));
    }

    [Fact]
    public async Task Verify_token_must_match_a_tenant()
    {
        await ConnectAsync();
        var token = (await Service().GetSettingsAsync(_tenant)).VerifyToken;
        Assert.False(string.IsNullOrEmpty(token));
        Assert.True(await Service().VerifyWebhookAsync("subscribe", token));
        Assert.False(await Service().VerifyWebhookAsync("subscribe", "nope"));
    }

    [Fact]
    public async Task Inbound_from_unknown_number_creates_one_lead_and_ignores_retries()
    {
        await ConnectAsync();
        var body = Inbound("923001234567", "wamid.1", "Price for 500 pouches?");
        await Service().ProcessWebhookAsync(body, _tenant);
        await Service().ProcessWebhookAsync(body, _tenant); // Meta retry

        var lead = Assert.Single(_db.Leads);
        Assert.Equal("Ali", lead.FirstName);
        Assert.Equal("Khan", lead.LastName);
        Assert.Equal("+923001234567", lead.Phone);
        Assert.Equal("WhatsApp", lead.Source);
        var msg = Assert.Single(_db.WhatsAppMessages);
        Assert.Equal(lead.Id, msg.LeadId);
        Assert.Equal("Price for 500 pouches?", msg.Body);

        await Service().ProcessWebhookAsync(Inbound("923001234567", "wamid.2", "hello?"), _tenant);
        Assert.Single(_db.Leads);
        Assert.Equal(2, _db.WhatsAppMessages.Count());
    }

    [Fact]
    public async Task Inbound_links_existing_lead_by_formatted_phone()
    {
        await ConnectAsync();
        var existing = new Lead { TenantId = _tenant, FirstName = "Sara", Phone = "0300-1234567", LeadCode = "LD-1" };
        _db.Leads.Add(existing);
        await _db.SaveChangesAsync();

        await Service().ProcessWebhookAsync(Inbound("923001234567", "wamid.1", "hi"), _tenant);

        Assert.Single(_db.Leads);
        Assert.Equal(existing.Id, _db.WhatsAppMessages.Single().LeadId);
    }

    [Fact]
    public async Task No_lead_when_auto_create_is_off()
    {
        await ConnectAsync(autoCreate: false);
        await Service().ProcessWebhookAsync(Inbound("923001234567", "wamid.1", "hi"), _tenant);
        Assert.Empty(_db.Leads);
        Assert.Null(_db.WhatsAppMessages.Single().LeadId);
    }

    [Fact]
    public async Task Free_text_needs_a_message_from_the_customer_in_the_last_24_hours()
    {
        await ConnectAsync();
        var dto = new SendWhatsAppTextDto { To = "+92 300 1234567", Body = "Hello" };
        await Assert.ThrowsAsync<ValidationException>(() => Service().SendTextAsync(dto, _tenant, Guid.NewGuid()));

        var old = DateTimeOffset.UtcNow.AddHours(-30).ToUnixTimeSeconds();
        await Service().ProcessWebhookAsync(Inbound("923001234567", "wamid.old", "hi", ts: old), _tenant);
        await Assert.ThrowsAsync<ValidationException>(() => Service().SendTextAsync(dto, _tenant, Guid.NewGuid()));

        await Service().ProcessWebhookAsync(Inbound("923001234567", "wamid.new", "hi again"), _tenant);
        _handler.Response = """{"messaging_product":"whatsapp","messages":[{"id":"wamid.out1"}]}""";
        var sent = await Service().SendTextAsync(dto, _tenant, Guid.NewGuid());

        Assert.Equal("sent", sent.Status);
        Assert.Equal("wamid.out1", sent.WaMessageId);
        Assert.Equal($"https://graph.facebook.com/v21.0/{PhoneNumberId}/messages", _handler.LastUri);
        Assert.Contains("\"to\":\"923001234567\"", _handler.LastBody);
        Assert.Equal("Bearer token", _handler.LastAuth);
    }

    [Fact]
    public async Task Template_send_and_status_updates_only_move_forward()
    {
        await ConnectAsync();
        _handler.Response = """{"messages":[{"id":"wamid.t1"}]}""";
        await Service().SendTemplateAsync(new SendWhatsAppTemplateDto
        {
            To = "923001234567", TemplateName = "order_ready", BodyParameters = ["Ali", "SO-42"],
        }, _tenant, Guid.NewGuid());
        Assert.Contains("\"name\":\"order_ready\"", _handler.LastBody);
        Assert.Contains("\"text\":\"SO-42\"", _handler.LastBody);

        await Service().ProcessWebhookAsync(Status("wamid.t1", "read"), _tenant);
        await Service().ProcessWebhookAsync(Status("wamid.t1", "delivered"), _tenant);
        Assert.Equal("read", _db.WhatsAppMessages.Single().Status);
    }

    [Fact]
    public async Task Meta_error_is_stored_and_reported()
    {
        await ConnectAsync();
        _handler.Status = HttpStatusCode.BadRequest;
        _handler.Response = """{"error":{"message":"Template name does not exist","code":132001}}""";
        var ex = await Assert.ThrowsAsync<ValidationException>(() => Service().SendTemplateAsync(
            new SendWhatsAppTemplateDto { To = "923001234567", TemplateName = "nope" }, _tenant, Guid.NewGuid()));
        Assert.Contains("Template name does not exist", ex.Message);
        Assert.Equal("failed", _db.WhatsAppMessages.Single().Status);
    }

    [Fact]
    public async Task Settings_never_return_secrets_and_keep_them_when_left_blank()
    {
        await ConnectAsync();
        var saved = await Service().SaveSettingsAsync(new UpdateWhatsAppSettingsDto
        {
            PhoneNumberId = PhoneNumberId, BusinessAccountId = "1861853785148360",
        }, _tenant, Guid.NewGuid());
        Assert.True(saved.HasAccessToken);
        Assert.True(saved.HasAppSecret);
        Assert.Equal("enc:token", _db.WhatsAppAccounts.Single().AccessTokenProtected);
    }

    [Fact]
    public async Task Same_number_cannot_be_connected_to_two_tenants()
    {
        await ConnectAsync();
        await Assert.ThrowsAsync<ValidationException>(() => Service().SaveSettingsAsync(new UpdateWhatsAppSettingsDto
        {
            PhoneNumberId = PhoneNumberId, BusinessAccountId = "1", AccessToken = "x",
        }, Guid.NewGuid(), Guid.NewGuid()));
    }

    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "enc:" + plaintext;
        public string Unprotect(string protectedValue) => protectedValue["enc:".Length..];
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Response { get; set; } = "{}";
        public string? LastUri, LastBody, LastAuth;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri?.ToString();
            LastAuth = request.Headers.Authorization?.ToString();
            LastBody = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status) { Content = new StringContent(Response, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
