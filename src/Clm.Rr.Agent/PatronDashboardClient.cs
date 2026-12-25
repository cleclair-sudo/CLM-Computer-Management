using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Clm.Rr.Core;

namespace Clm.Rr.Agent;

internal sealed class PatronDashboardClient : IDisposable
{
    private readonly HttpClient client;
    private readonly Uri endpoint;

    public PatronDashboardClient(AgentConfig config)
    {
        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.Key);
        client.DefaultRequestHeaders.Add("X-Workstation-Id", config.WorkstationId.ToString());
        endpoint = new Uri(new Uri(config.ServerUrl), "/api/workstations/patron/");
    }

    public Task<PatronSessionResult?> ReserveAsync(Guid id, string username, string passcode,
        CancellationToken cancellationToken)
    {
        return SendAsync("reserve", new PatronReservationRequest(id, username, passcode), cancellationToken);
    }

    public async Task<bool> AuthenticateStaffAsync(string username, string password, CancellationToken token)
    {
        using var response = await client.PostAsJsonAsync(new Uri(endpoint, "staff-login"),
            new WorkstationStaffLogin(username, password), token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return false;
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new InvalidOperationException("Too many staff login attempts. Wait one minute before trying again.");
        }

        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            throw new InvalidDataException("The dashboard returned an unexpected staff login response.");
        }

        return true;
    }

    public async Task<PrintQuote> PrintAsync(PrintBillingRequest request, string action, CancellationToken token)
    {
        using var response = await client.PostAsJsonAsync(new Uri(endpoint, $"print/{action}"),
            request, token);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var error = await response.Content.ReadFromJsonAsync<PrintError>(token);
            throw new InvalidOperationException(error?.Message ?? "The print request was declined.");
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PrintQuote>(token)
            ?? throw new InvalidDataException("The dashboard returned an empty print response.");
    }

    private sealed record PrintError(string Message);

    public async Task ReportInventoryAsync(InventoryApp[] apps, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(new Uri(endpoint, "inventory"),
            new AppInventoryRequest(apps), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<AppBlocklistSettings> GetAppBlocklistAsync(CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(endpoint, "blocklist"), cancellationToken);
        response.EnsureSuccessStatusCode();
        var settings = await response.Content.ReadFromJsonAsync<AppBlocklistSettings>(cancellationToken)
            ?? throw new InvalidDataException("The dashboard returned an empty app blocklist.");
        if (!AppInventoryRules.IsValidBlocklist(settings.Apps))
        {
            throw new InvalidDataException("The dashboard returned an invalid app blocklist.");
        }

        return settings;
    }

    public async Task<string> SignInModeAsync(CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(endpoint, "settings"), cancellationToken);
        response.EnsureSuccessStatusCode();
        var settings = await response.Content.ReadFromJsonAsync<PatronSignInSettings>(cancellationToken);
        if (settings?.SignInMode is not ("both" or "username" or "passcode"))
        {
            throw new InvalidDataException("The dashboard returned an invalid patron sign-in mode.");
        }

        return settings.SignInMode;
    }

    public async Task<PatronCleanupSettings> CleanupSettingsAsync(CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(
            new Uri(endpoint, "cleanup?browserPolicies=1&appBaselines=1&firefoxPasswordCleanup=1"), cancellationToken);
        response.EnsureSuccessStatusCode();
        var settings = await response.Content.ReadFromJsonAsync<PatronCleanupSettings>(cancellationToken)
            ?? throw new InvalidDataException("The dashboard returned empty cleanup settings.");
        PatronCleanup.Validate(settings.Directories);
        if (settings.Browsers is null)
        {
            throw new InvalidDataException("Update the dashboard before using this agent's browser settings.");
        }
        PatronCleanup.ValidateBrowserProfiles(settings.Directories, settings.Browsers);
        if (settings.AppBaseline is null)
        {
            throw new InvalidDataException("Update the dashboard before using this agent's application baselines.");
        }
        PatronCleanup.ValidateAppBaseline(settings.Directories, settings.AppBaseline);
        if (settings.AppBaseline.Firefox && settings.FirefoxPasswordCleanupVersion != 1)
        {
            throw new InvalidDataException("Update the dashboard before enabling Firefox password cleanup.");
        }
        return settings;
    }

    public Task<PatronSessionResult?> StartAsync(Guid id, CancellationToken cancellationToken)
    {
        return SendAsync("start", new PatronSessionRequest(id), cancellationToken);
    }

    public Task<PatronSessionResult?> StatusAsync(Guid id, CancellationToken cancellationToken)
    {
        return SendAsync("status", new PatronSessionRequest(id), cancellationToken);
    }

    public async Task<PatronSessionResult?> CurrentAsync(CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync(new Uri(endpoint, "current"), null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PatronSessionResult>(cancellationToken)
            ?? throw new InvalidDataException("The dashboard returned an empty patron session response.");
    }

    public async Task FinishAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(new Uri(endpoint, "finish"),
            new PatronSessionRequest(id), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<bool> CancelUnstartedAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(new Uri(endpoint, "cancel-unstarted"),
            new PatronSessionRequest(id), cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    private async Task<PatronSessionResult?> SendAsync<T>(string action, T request,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(new Uri(endpoint, action), request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PatronSessionResult>(cancellationToken)
            ?? throw new InvalidDataException("The dashboard returned an empty patron session response.");
    }

    public void Dispose()
    {
        client.Dispose();
    }
}
