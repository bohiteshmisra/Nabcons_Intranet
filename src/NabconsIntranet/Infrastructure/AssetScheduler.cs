using NabconsIntranet.Data;

namespace NabconsIntranet.Infrastructure;

/// <summary>Runs the asset reminders once per office day, at or after Assets:ReminderHour (DD-09 §7). The last run date is kept in AssetState.</summary>
public sealed class AssetScheduler(AssetRegister register, AssetOptions o, AuditService audit, ILogger<AssetScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!o.Enabled) return;
        try { await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var r = register.RunDailyIfDue();
                if (r != null) audit.Log("Asset.Reminders", "System", null, r.Count == 0 ? "No reminders due" : string.Join("; ", r), "system (asset reminders)");
            }
            catch (Exception ex) { log.LogError(ex, "Asset reminders failed"); }
            try { await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
