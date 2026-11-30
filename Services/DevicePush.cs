using System.Globalization;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Microsoft.EntityFrameworkCore;
using RondiTrack.Data;

namespace RondiTrack.Services;

public record CyclePush(string Title, string Body, IReadOnlyDictionary<string, string> Data);

public interface IDevicePushSender
{
    // False means the installation is permanently invalid. Transient failures throw.
    Task<bool> Send(string installationId, CyclePush push, CancellationToken cancellationToken);
}

public sealed class FirebaseDevicePushSender(FirebaseMessaging messaging) : IDevicePushSender
{
    public static IDevicePushSender Create(IServiceProvider services)
    {
        var path = services.GetRequiredService<IConfiguration>()["Firebase:ServiceAccountPath"];
        if (string.IsNullOrWhiteSpace(path))
            return new LoggingSender(services.GetRequiredService<ILogger<FirebaseDevicePushSender>>());

        var app = FirebaseApp.Create(new AppOptions
        {
            Credential = CredentialFactory.FromFile<ServiceAccountCredential>(path).ToGoogleCredential()
        }, Guid.NewGuid().ToString());
        return new FirebaseDevicePushSender(FirebaseMessaging.GetMessaging(app));
    }

    public async Task<bool> Send(string installationId, CyclePush push, CancellationToken cancellationToken)
    {
        try
        {
            await messaging.SendAsync(new Message
            {
                Fid = installationId,
                Notification = new Notification { Title = push.Title, Body = push.Body },
                Data = push.Data,
                Android = new AndroidConfig
                {
                    Notification = new AndroidNotification
                    {
                        ChannelId = "stokvel_updates",
                        Visibility = NotificationVisibility.PRIVATE
                    }
                }
            }, cancellationToken);
            return true;
        }
        catch (FirebaseMessagingException error) when (error.MessagingErrorCode == MessagingErrorCode.Unregistered)
        {
            return false;
        }
    }

    private sealed class LoggingSender(ILogger logger) : IDevicePushSender
    {
        public Task<bool> Send(string installationId, CyclePush push, CancellationToken cancellationToken)
        {
            logger.LogInformation("Skipped cycle push because Firebase is not configured.");
            return Task.FromResult(true);
        }
    }
}

public sealed class ContributionPush(
    RondiTrackDbContext db, IServiceProvider services, ILogger<ContributionPush> logger)
{
    public async Task Notify(int memberId, int stokvelId, int cycleId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var cancellationToken = timeout.Token;
        try
        {
            var sender = services.GetRequiredService<IDevicePushSender>();
            var devices = await db.DeviceInstallations.AsNoTracking()
                .Where(x => x.UserId == memberId).ToListAsync(cancellationToken);
            var push = new CyclePush("RondiTrack", "There’s an update on your stokvel.",
                new Dictionary<string, string>
                {
                    ["type"] = "cycle_update",
                    ["stokvelId"] = stokvelId.ToString(CultureInfo.InvariantCulture),
                    ["cycleId"] = cycleId.ToString(CultureInfo.InvariantCulture)
                });
            foreach (var device in devices)
            {
                try
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    if (await sender.Send(device.InstallationId, push, cancellationToken)) continue;

                    // An old delivery response must never remove a newer registration.
                    await db.DeviceInstallations.Where(x => x.InstallationId == device.InstallationId &&
                        x.Registration == device.Registration).ExecuteDeleteAsync(cancellationToken);
                }
                catch (Exception error)
                {
                    logger.LogWarning("Cycle push failed ({ErrorType}).", error.GetType().Name);
                }
            }
        }
        catch (Exception error)
        {
            logger.LogWarning("Cycle push unavailable ({ErrorType}).", error.GetType().Name);
        }
    }
}
