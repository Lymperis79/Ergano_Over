using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ErganiManager.ErganiApi.Models;
using Microsoft.Extensions.Logging;

namespace ErganiManager.ErganiApi.Services;

/// <summary>
/// HTTP client for the Ergani REST API.
/// Authentication: JWT Bearer token obtained from POST /Authentication.
/// Tokens are cached per (BaseUrl + Username) key and refreshed automatically.
/// </summary>
public class ErganiClient : IErganiClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ErganiClient> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly ConcurrentDictionary<string, ErganiTokenCache> _tokenCache = new();

    public ErganiClient(IHttpClientFactory httpClientFactory, ILogger<ErganiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    // ── Public submission methods ─────────────────────────────────────────

    public Task<ErganiCallResult<List<ErganiSubmissionResponse>>> SubmitWorkCardAsync(
        ErganiCredentials credentials, WorkCardSubmissionEnvelope envelope,
        CancellationToken ct = default)
        => PostAsync<WorkCardSubmissionEnvelope, List<ErganiSubmissionResponse>>(
            credentials, ErganiEndpoints.WorkCardSubmitPath, envelope, ct);

    public Task<ErganiCallResult<List<ErganiSubmissionResponse>>> SubmitDailyScheduleAsync(
        ErganiCredentials credentials, List<CompanyDailyScheduleSubmission> submissions,
        CancellationToken ct = default)
        => PostAsync<WtoScheduleRequest, List<ErganiSubmissionResponse>>(
            credentials, ErganiEndpoints.DailyScheduleSubmitPath, WtoScheduleRequestBuilder.BuildDaily(submissions), ct);

    public Task<ErganiCallResult<List<ErganiSubmissionResponse>>> SubmitWeeklyScheduleAsync(
        ErganiCredentials credentials, List<CompanyWeeklyScheduleSubmission> submissions,
        CancellationToken ct = default)
        => PostAsync<WtoScheduleRequest, List<ErganiSubmissionResponse>>(
            credentials, ErganiEndpoints.WeeklyScheduleSubmitPath, WtoScheduleRequestBuilder.BuildWeekly(submissions), ct);

    public Task<ErganiCallResult<List<ErganiSubmissionResponse>>> SubmitOvertimeAsync(
        ErganiCredentials credentials, List<CompanyOvertimeSubmission> submissions,
        CancellationToken ct = default)
        => PostAsync<OvertimeRequestBody, List<ErganiSubmissionResponse>>(
            credentials, ErganiEndpoints.OvertimeSubmitPath, OvertimeRequestBody.From(submissions), ct);

    public Task<ErganiCallResult<List<ErganiSubmissionResponse>>> SubmitLeaveAsync(
        ErganiCredentials credentials, List<CompanyLeaveSubmission> submissions,
        CancellationToken ct = default)
        => PostAsync<LeaveRequestBody, List<ErganiSubmissionResponse>>(
            credentials, ErganiEndpoints.LeaveSubmitPath, LeaveRequestBody.From(submissions), ct);

    // ── Authentication ────────────────────────────────────────────────────

    public async Task<ErganiAuthResponse?> AuthenticateAsync(
        ErganiCredentials credentials, CancellationToken ct = default)
    {
        var client = BuildClient(credentials.BaseUrl);
        var body   = JsonSerializer.Serialize(new ErganiAuthRequest
        {
            Username = credentials.Username,
            Password = credentials.Password,
            Usertype = credentials.Usertype
        }, JsonOptions);

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var response = await client.PostAsync(ErganiEndpoints.AuthPath, content, ct);
        if (!response.IsSuccessStatusCode) return null;

        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<ErganiAuthResponse>(json, JsonOptions);
    }

    public async Task<bool> TestCredentialsAsync(
        ErganiCredentials credentials, CancellationToken ct = default)
    {
        try
        {
            var token = await AuthenticateAsync(credentials, ct);
            return token != null && !string.IsNullOrEmpty(token.AccessToken);
        }
        catch { return false; }
    }

    // ── Data retrieval (WebServices) ──────────────────────────────────────

    public async Task<List<ErganiServiceDefinition>> GetServicesListAsync(
        ErganiCredentials credentials, CancellationToken ct = default)
    {
        var token  = await GetOrRefreshTokenAsync(credentials, ct);
        var client = BuildAuthenticatedClient(credentials.BaseUrl, token);
        var resp   = await client.GetAsync(ErganiEndpoints.ServicesListPath, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<List<ErganiServiceDefinition>>(json, JsonOptions) ?? new();
    }

    public async Task<JsonDocument> ExecuteServiceAsync(
        ErganiCredentials credentials, string serviceCode,
        List<ErganiServiceParameterValue>? parameters = null,
        CancellationToken ct = default)
    {
        var token  = await GetOrRefreshTokenAsync(credentials, ct);
        var client = BuildAuthenticatedClient(credentials.BaseUrl, token);

        var req = new ErganiExecuteServiceRequest
        {
            ServiceCode = serviceCode,
            Parameters  = parameters ?? new()
        };

        using var content = new StringContent(
            JsonSerializer.Serialize(req, JsonOptions), Encoding.UTF8, "application/json");

        var resp = await client.PostAsync(ErganiEndpoints.ExecuteServicePath, content, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        return JsonDocument.Parse(json);
    }

    public async Task<List<ErganiSubmissionType>> GetSubmissionsLookupAsync(
        ErganiCredentials credentials, CancellationToken ct = default)
    {
        var token  = await GetOrRefreshTokenAsync(credentials, ct);
        var client = BuildAuthenticatedClient(credentials.BaseUrl, token);
        var resp   = await client.GetAsync(ErganiEndpoints.SubmissionsLookupPath, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<List<ErganiSubmissionType>>(json, JsonOptions) ?? new();
    }

    public async Task<ErganiDocumentResult> GetDocumentAsync(
        ErganiCredentials credentials, string submissionCode, string protocol, DateOnly submittedDate, CancellationToken ct = default)
    {
        var result = new ErganiDocumentResult();
        try
        {
            var token = await GetOrRefreshTokenAsync(credentials, ct);
            var client = BuildAuthenticatedClient(credentials.BaseUrl, token);
            var path = $"{submissionCode.Trim('/') }?protocol={Uri.EscapeDataString(protocol)}&submittedDate={submittedDate:yyyyMMdd}";
            using var response = await client.GetAsync(path, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            result.RawResponse = body;
            result.HttpStatusCode = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                result.ErrorMessage = $"Ergani returned HTTP {(int)response.StatusCode}.";
                return result;
            }
            result.PdfBytes = DecodePdfBase64(body);
            if (result.PdfBytes == null || result.PdfBytes.Length == 0)
            {
                result.ErrorMessage = "Ergani returned a response, but no PDF Base64 content could be found.";
                return result;
            }
            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
            return result;
        }
    }

    private static byte[]? DecodePdfBase64(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var text = body.Trim();
        if (text.StartsWith("\"", StringComparison.Ordinal) && text.EndsWith("\"", StringComparison.Ordinal))
        {
            try { text = JsonSerializer.Deserialize<string>(text) ?? text; } catch { }
        }
        try { return Convert.FromBase64String(text); } catch { }
        try
        {
            using var doc = JsonDocument.Parse(text);
            return FindBase64(doc.RootElement);
        }
        catch { return null; }
    }

    private static byte[]? FindBase64(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            try { return Convert.FromBase64String(element.GetString() ?? string.Empty); } catch { return null; }
        }
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var found = FindBase64(property.Value);
                if (found != null) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindBase64(item);
                if (found != null) return found;
            }
        }
        return null;
    }

    // ── Token management ──────────────────────────────────────────────────

    private async Task<string> GetOrRefreshTokenAsync(
        ErganiCredentials credentials, CancellationToken ct)
    {
        var key = $"{credentials.BaseUrl}|{credentials.Username}";

        if (_tokenCache.TryGetValue(key, out var cached) && cached.IsAccessTokenValid)
            return cached.AccessToken;

        if (cached != null && cached.IsRefreshTokenValid)
        {
            try
            {
                var client  = BuildClient(credentials.BaseUrl);
                var reqBody = JsonSerializer.Serialize(new ErganiRefreshRequest
                {
                    AccessToken  = cached.AccessToken,
                    RefreshToken = cached.RefreshToken
                }, JsonOptions);

                using var content = new StringContent(reqBody, Encoding.UTF8, "application/json");
                var resp = await client.PostAsync(ErganiEndpoints.AuthRefreshPath, content, ct);

                if (resp.IsSuccessStatusCode)
                {
                    var json   = await resp.Content.ReadAsStringAsync(ct);
                    var newAuth = JsonSerializer.Deserialize<ErganiAuthResponse>(json, JsonOptions);
                    if (newAuth != null)
                    {
                        var newCache = ToTokenCache(newAuth);
                        _tokenCache[key] = newCache;
                        return newCache.AccessToken;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ergani token refresh failed — re-authenticating.");
            }
        }

        // Full re-authentication
        var auth = await AuthenticateAsync(credentials, ct)
            ?? throw new InvalidOperationException(
                "Ergani authentication failed. Check credentials in Company settings.");

        var tokenCache = ToTokenCache(auth);
        _tokenCache[key] = tokenCache;
        return tokenCache.AccessToken;
    }

    private static ErganiTokenCache ToTokenCache(ErganiAuthResponse auth) => new()
    {
        AccessToken       = auth.AccessToken,
        RefreshToken      = auth.RefreshToken,
        ExpiresAt         = DateTimeOffset.UtcNow.AddSeconds(auth.AccessTokenExpiredSeconds),
        RefreshExpiresAt  = auth.RefreshTokenExpired
    };

    // ── Core POST: submissions are never automatically retried ────────────

    private async Task<ErganiCallResult<TResponse>> PostAsync<TPayload, TResponse>(
        ErganiCredentials credentials, string path,
        TPayload payload, CancellationToken ct)
    {
        var requestJson = JsonSerializer.Serialize(payload, JsonOptions);
        var result = new ErganiCallResult<TResponse>
        {
            RequestPayloadJson = requestJson
        };
        var stopwatch = Stopwatch.StartNew();
        var requestStarted = false;

        try
        {
            // Acquire the token before sending the submission. Once the POST is
            // issued, a failed/interrupted response may mean Ergani processed it.
            var token = await GetOrRefreshTokenAsync(credentials, ct);
            var client = BuildAuthenticatedClient(credentials.BaseUrl, token);

            using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
            requestStarted = true;
            using var response = await client.PostAsync(path, content, ct);

            var responseBody = await response.Content.ReadAsStringAsync(ct);
            result.ResponseRawJson = responseBody;
            result.HttpStatusCode = (int)response.StatusCode;

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                result.Success = false;
                result.IsOutcomeUnknown = true;
                result.ErrorMessage =
                    "Ergani rejected the submission (HTTP 401). No automatic retry was made; verify the credentials/token and submission status before submitting again.";
                return result;
            }

            if ((int)response.StatusCode >= 500)
            {
                result.Success = false;
                result.IsServiceUnavailable = true;
                result.IsOutcomeUnknown = true;
                result.ErrorMessage =
                    $"Outcome unknown: Ergani returned HTTP {(int)response.StatusCode}. The server may have processed the submission before the error. Verify its status in Ergani before submitting again.";
                return result;
            }

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                result.Success = false;
                result.IsBusinessError = true;
                try
                {
                    using var doc = JsonDocument.Parse(responseBody);
                    result.BusinessErrorDescription =
                        doc.RootElement.TryGetProperty("message", out var msg)
                            ? msg.GetString() : responseBody;
                }
                catch
                {
                    result.BusinessErrorDescription = responseBody;
                }

                result.ErrorMessage = result.BusinessErrorDescription;
                return result;
            }

            if (!response.IsSuccessStatusCode)
            {
                result.Success = false;
                result.IsOutcomeUnknown = true;
                result.ErrorMessage = $"Ergani returned HTTP {(int)response.StatusCode}; verify in Ergani before submitting again.";
                return result;
            }

            try
            {
                result.Data = JsonSerializer.Deserialize<TResponse>(responseBody, JsonOptions);
                if (result.Data == null || (result.Data is System.Collections.ICollection collection && collection.Count == 0))
                {
                    result.Success = false;
                    result.IsOutcomeUnknown = true;
                    result.ErrorMessage = "Outcome unknown: Ergani returned an empty or missing acknowledgement. Verify the submission in Ergani before submitting again.";
                    return result;
                }
                if (result.Data is List<ErganiSubmissionResponse> submissionResponses
                    && submissionResponses.All(response => string.IsNullOrWhiteSpace(response.Protocol)
                        && string.IsNullOrWhiteSpace(response.Description)))
                {
                    result.Success = false;
                    result.IsOutcomeUnknown = true;
                    result.ErrorMessage = "Outcome unknown: Ergani returned no protocol or rejection details. Verify the submission in Ergani before submitting again.";
                    return result;
                }
                result.Success = true;
                _logger.LogInformation("Ergani {Path} submission completed successfully.", path);
            }
            catch (JsonException jex)
            {
                result.Success = false;
                result.IsOutcomeUnknown = true;
                result.ErrorMessage =
                    "Outcome unknown: Ergani returned a successful HTTP status, but its response could not be parsed. Verify the submission in Ergani before submitting again.";
                _logger.LogError(jex, "Ergani response parse error at {Path}.", path);
            }
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            result.Success = false;
            result.IsOutcomeUnknown = requestStarted;
            result.ErrorMessage = requestStarted
                ? "Outcome unknown: the submission was interrupted after the request started. Verify its status in Ergani before submitting again."
                : "Request cancelled before the submission was sent.";
        }
        catch (TaskCanceledException)
        {
            result.Success = false;
            result.IsServiceUnavailable = true;
            result.IsOutcomeUnknown = true;
            result.ErrorMessage =
                "Outcome unknown: the submission timed out. Ergani may have processed it. Verify its status in Ergani before submitting again.";
        }
        catch (HttpRequestException hEx)
        {
            result.Success = false;
            result.IsServiceUnavailable = true;
            result.IsOutcomeUnknown = requestStarted;
            result.ErrorMessage = requestStarted
                ? $"Outcome unknown: the connection failed after the submission started ({hEx.Message}). Verify its status in Ergani before submitting again."
                : $"Network error before the submission was sent: {hEx.Message}";
        }
        finally
        {
            stopwatch.Stop();
            result.DurationMs = stopwatch.ElapsedMilliseconds;
        }

        return result;
    }

    // ── HTTP client factory helpers ───────────────────────────────────────

    private static readonly HashSet<string> AllowedApiHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "eservices.yeka.gr",
        "trialv2eservices.yeka.gr"
    };

    private static Uri ValidateBaseUrl(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var apiUri) ||
            !string.Equals(apiUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !AllowedApiHosts.Contains(apiUri.Host) ||
            !string.IsNullOrEmpty(apiUri.UserInfo))
        {
            throw new InvalidOperationException(
                "The Ergani API URL is not allowed. Use HTTPS with either " +
                "https://eservices.yeka.gr or https://trialv2eservices.yeka.gr.");
        }

        return apiUri;
    }

    private HttpClient BuildClient(string baseUrl)
    {
        var apiUri = ValidateBaseUrl(baseUrl);

        var client = _httpClientFactory.CreateClient("ErganiApi");
        client.BaseAddress = new Uri(apiUri.ToString().TrimEnd('/') + "/");
        client.Timeout     = ErganiEndpoints.RequestTimeout;
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(
            new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private HttpClient BuildAuthenticatedClient(string baseUrl, string bearerToken)
    {
        var client = BuildClient(baseUrl);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken);
        return client;
    }
}
