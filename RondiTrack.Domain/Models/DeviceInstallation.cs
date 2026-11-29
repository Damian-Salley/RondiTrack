namespace RondiTrack.Models;

public class DeviceInstallation
{
    public required string InstallationId { get; init; }
    public int UserId { get; init; }
    public Guid Registration { get; init; }
}
