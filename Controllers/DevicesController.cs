using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RondiTrack.Data;

namespace RondiTrack.Controllers;

[ApiController, Authorize, Route("api/v1/me/devices")]
public class DevicesController(RondiTrackDbContext db) : ControllerBase
{
    private const string FidPattern = @"\A[c-f][A-Za-z0-9_-]{21}\z";
    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue("sub")!);

    public record RegisterDeviceRequest([Required, RegularExpression(FidPattern)] string InstallationId);

    [HttpPost]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Register(RegisterDeviceRequest request, CancellationToken cancellationToken)
    {
        // A single upsert gives the installation one owner even when two registrations race.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "DeviceInstallations" ("InstallationId", "UserId", "Registration")
            VALUES ({request.InstallationId}, {UserId}, {Guid.NewGuid()})
            ON CONFLICT ("InstallationId") DO UPDATE
            SET "UserId" = EXCLUDED."UserId", "Registration" = EXCLUDED."Registration"
            """, cancellationToken);
        return NoContent();
    }

    [HttpDelete("{installationId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Unregister([RegularExpression(FidPattern)] string installationId,
        CancellationToken cancellationToken)
    {
        // A delayed sign-out from the previous owner must leave the new owner registered.
        await db.DeviceInstallations.Where(x => x.InstallationId == installationId && x.UserId == UserId)
            .ExecuteDeleteAsync(cancellationToken);
        return NoContent();
    }
}
