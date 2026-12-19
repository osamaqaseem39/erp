using ERP.Application.Core;

namespace ERP.Api.Workers;

/// <summary>Emails pending approval notifications via tenant SMTP (best effort; in-app delivery never depends on it).</summary>
public sealed class NotificationEmailWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<NotificationEmailWorker> _logger;
    private readonly IConfiguration _config;

    public NotificationEmailWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<NotificationEmailWorker> logger)
    {
        _scopes = scopes;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = Math.Max(5, _config.GetValue("Notifications:EmailPollSeconds", 30));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_config.GetValue("Notifications:EmailEnabled", true))
                {
                    using var scope = _scopes.CreateScope();
                    var svc = scope.ServiceProvider.GetRequiredService<IUserNotificationService>();
                    await svc.DispatchEmailsAsync(50, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Notification email worker tick failed."); }

            try { await Task.Delay(TimeSpan.FromSeconds(seconds), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
