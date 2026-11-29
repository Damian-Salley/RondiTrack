using System.Net;
using Microsoft.AspNetCore.Hosting;
using RondiTrack.Services;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using RondiTrack.Data;
using RondiTrack.Data.Seeding;
using RondiTrack.Models;
using RondiTrack.Tests.TestSupport;

namespace RondiTrack.Tests;

public class Assignment101Tests
{
    [Fact]
    public async Task Seed_IsIdempotent_HasThreePersonasAndScopedRoles()
    {
        await using var factory = new PostgresApiFactory();
        await factory.InitializeAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RondiTrackDbContext>();
        await DevelopmentDataSeeder.SeedAsync(db);
        await DevelopmentDataSeeder.SeedAsync(db);
        var users = await db.Users.ToListAsync();
        Assert.Equal(3, users.Count);
        var demo = users.Single(u => u.Email == "assignment71-demo@ronditrack.example");
        var newcomer = users.Single(u => u.Email == "assignment101-new@ronditrack.example");
        var roles = await db.StokvelMembers.Where(m => m.UserId == demo.Id)
            .OrderBy(m => m.StokvelId).Select(m => m.Role).ToListAsync();
        Assert.Equal(new[] { "Treasurer", "Member" }, roles);
        Assert.False(await db.StokvelMembers.AnyAsync(m => m.UserId == newcomer.Id));
    }

    [Fact]
    public async Task Confirmation_EnforcesMembershipRoleStatusAndPersists()
    {
        await using var factory = new PostgresApiFactory();
        await factory.InitializeAsync();
        int stokvelId, cycleId, memberId, treasurerId, newcomerId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RondiTrackDbContext>();
            await DevelopmentDataSeeder.SeedAsync(db);
            stokvelId = (await db.Stokvels.SingleAsync(s => s.Name == "Community Savings")).Id;
            cycleId = (await db.ContributionCycles.SingleAsync(c => c.StokvelId == stokvelId && c.Status == "Active")).Id;
            treasurerId = (await db.Users.SingleAsync(u => u.FirstName == "Demo")).Id;
            memberId = (await db.Users.SingleAsync(u => u.FirstName == "Sample")).Id;
            newcomerId = (await db.Users.SingleAsync(u => u.FirstName == "New")).Id;
        }
        var client = factory.CreateClient();
        var route = $"/api/v1/stokvels/{stokvelId}/cycles/{cycleId}/contributions/{treasurerId}/confirm";
        SignIn(client, factory, newcomerId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(route, null)).StatusCode);
        SignIn(client, factory, memberId);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(route, null)).StatusCode);
        SignIn(client, factory, treasurerId);
        var response = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Confirmed", row.GetProperty("status").GetString());
        Assert.Equal(25000, row.GetProperty("amountCents").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(route, null)).StatusCode);
        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<RondiTrackDbContext>();
        Assert.Equal("Confirmed", (await verifyDb.Contributions.FindAsync(stokvelId, treasurerId, cycleId))!.Status);
        var closed = await verifyDb.ContributionCycles.SingleAsync(c => c.StokvelId == stokvelId && c.Status == "Closed");
        verifyDb.Contributions.Add(new Contribution(treasurerId, stokvelId, closed.Id, 250m));
        await verifyDb.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(
            $"/api/v1/stokvels/{stokvelId}/cycles/{closed.Id}/contributions/{treasurerId}/confirm", null)).StatusCode);
    }

    [Fact]
    public async Task OpenApi_ExportsCurrentCentsAndDetailContract()
    {
        await using var factory = new PostgresApiFactory();
        await factory.InitializeAsync();
        var client = factory.CreateClient();
        var json = await client.GetStringAsync("/openapi/v1.json");
        using var doc = JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty(Devices).GetProperty("post").GetProperty("responses").TryGetProperty("204", out _));
        Assert.True(paths.GetProperty($"{Devices}/{{installationId}}").GetProperty("delete")
            .GetProperty("responses").TryGetProperty("204", out _));
        var schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.GetProperty("HomeStokvelResponse").GetProperty("properties").TryGetProperty("arrearsCents", out _));
        var cycle = schemas.GetProperty("ContributionCycleResponse").GetProperty("properties");
        Assert.True(cycle.TryGetProperty("status", out _));
        Assert.True(cycle.TryGetProperty("dueDateUtc", out _));
        Assert.True(cycle.TryGetProperty("requiredContributionCents", out _));
        Assert.True(schemas.GetProperty("ContributionResponse").GetProperty("properties").TryGetProperty("amountCents", out _));
        // Optional export is generated by the real application, never hand-written JSON.
        var export = Environment.GetEnvironmentVariable("RONDITRACK_CONTRACT_EXPORT");
        if (!string.IsNullOrEmpty(export)) await File.WriteAllTextAsync(export, json);
    }

    private const string Devices = "/api/v1/me/devices";
    private const string Shared = "cabcdefghijklmnopqrstu";
    private const string Personal = "dabcdefghijklmnopqrstu";
    private const string Gone = "eabcdefghijklmnopqrstu";

    [Fact]
    public async Task Devices_ValidateAndTransferWithoutAllowingOldOwnerToDelete()
    {
        await using var factory = new PostgresApiFactory();
        await factory.InitializeAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RondiTrackDbContext>();
        await DevelopmentDataSeeder.SeedAsync(db);
        var users = await db.Users.OrderBy(x => x.Id).Select(x => x.Id).ToListAsync();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Register(client, Shared)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync($"{Devices}/{Shared}")).StatusCode);
        SignIn(client, factory, users[0]);
        Assert.Equal(HttpStatusCode.BadRequest, (await Register(client, "invalid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"{Devices}/invalid")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Register(client, Shared)).StatusCode);
        SignIn(client, factory, users[1]);
        Assert.Equal(HttpStatusCode.NoContent, (await Register(client, Shared)).StatusCode);
        SignIn(client, factory, users[0]);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Devices}/{Shared}")).StatusCode);
        Assert.Equal(users[1], (await db.DeviceInstallations.AsNoTracking().SingleAsync()).UserId);
        SignIn(client, factory, users[1]);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Devices}/{Shared}")).StatusCode);
        Assert.Empty(await db.DeviceInstallations.ToListAsync());
    }

    [Fact]
    public async Task Confirmation_PushesAfterCommit_OnlyToCurrentOwner_WithPrivatePayload()
    {
        var sender = new RecordingSender();
        await using var factory = new PushFactory(sender);
        await factory.InitializeAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RondiTrackDbContext>();
        await DevelopmentDataSeeder.SeedAsync(db);
        var stokvel = await db.Stokvels.SingleAsync(s => s.Name == "Community Savings");
        var cycle = await db.ContributionCycles.SingleAsync(c => c.StokvelId == stokvel.Id && c.Status == "Active");
        var recipient = await db.Users.SingleAsync(u => u.FirstName == "Demo");
        var other = await db.Users.SingleAsync(u => u.FirstName == "Sample");
        sender.Status = async () => await db.Contributions.AsNoTracking()
            .Where(x => x.StokvelId == stokvel.Id && x.Cycle == cycle.Id && x.UserId == recipient.Id)
            .Select(x => x.Status).SingleAsync();

        using var client = factory.CreateClient();
        SignIn(client, factory, recipient.Id);
        foreach (var id in new[] { Shared, Personal, Gone })
            Assert.Equal(HttpStatusCode.NoContent, (await Register(client, id)).StatusCode);
        SignIn(client, factory, other.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await Register(client, Shared)).StatusCode);
        var route = $"/api/v1/stokvels/{stokvel.Id}/cycles/{cycle.Id}/contributions/{recipient.Id}/confirm";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(route, null)).StatusCode);
        Assert.Empty(sender.Deliveries);
        SignIn(client, factory, recipient.Id);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(route, null)).StatusCode);

        Assert.Equal(new[] { Personal, Gone }, sender.Deliveries.Select(x => x.Id).Order().ToArray());
        Assert.All(sender.Deliveries, delivery =>
        {
            Assert.Equal("Confirmed", delivery.Status);
            var push = delivery.Push;
            var fields = new[] { push.Title, push.Body }.Concat(push.Data.Keys).Concat(push.Data.Values);
            foreach (var field in fields)
            foreach (var privateValue in new[] { recipient.FirstName, recipient.LastName, recipient.Email,
                stokvel.Name, "25000", "R\u00a0250,00", "45000", "R\u00a0450,00" })
                Assert.DoesNotContain(privateValue, field, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("RondiTrack", push.Title);
            Assert.Equal("There’s an update on your stokvel.", push.Body);
            Assert.Equal(3, push.Data.Count);
            Assert.Equal("cycle_update", push.Data["type"]);
            Assert.Equal(stokvel.Id.ToString(), push.Data["stokvelId"]);
            Assert.Equal(cycle.Id.ToString(), push.Data["cycleId"]);
        });
        Assert.False(await db.DeviceInstallations.AnyAsync(x => x.InstallationId == Gone));
        Assert.True(await db.DeviceInstallations.AnyAsync(x => x.InstallationId == Personal));
    }

    private static Task<HttpResponseMessage> Register(HttpClient client, string installationId) =>
        client.PostAsJsonAsync(Devices, new { installationId });

    private sealed class PushFactory(RecordingSender sender) : PostgresApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton<IDevicePushSender>(sender));
        }
    }

    private sealed class RecordingSender : IDevicePushSender
    {
        public List<(string Id, CyclePush Push, string Status)> Deliveries { get; } = [];
        public Func<Task<string>> Status { get; set; } = null!;

        public async Task<bool> Send(string installationId, CyclePush push, CancellationToken cancellationToken)
        {
            Deliveries.Add((installationId, push, await Status()));
            if (installationId == Personal) throw new HttpRequestException("Synthetic transient failure.");
            return installationId != Gone;
        }
    }

    private static void SignIn(HttpClient client, PostgresApiFactory factory, int userId)
    {
        using var scope = factory.Services.CreateScope();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var token = new JwtSecurityToken("RondiTrack", "RondiTrack",
            [new Claim(JwtRegisteredClaimNames.Sub, userId.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Convert.FromBase64String(config["Jwt:Key"]!)),
                SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", new JwtSecurityTokenHandler().WriteToken(token));
    }
}
