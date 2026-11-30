using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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

    private const int MaxRetries = 3;
    private static readonly TimeSpan[] RetryDelays =
    {
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30)
    };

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

    // ── Core POST with retry ──────────────────────────────────────────────

    private async Task<ErganiCallResult<TResponse>> PostAsync<TPayload, TResponse>(
        ErganiCredentials credentials, string path,
        TPayload payload, CancellationToken ct)
    {
        var result     = new ErganiCallResult<TResponse>();
        var requestJson = JsonSerializer.Serialize(payload, JsonOptions);
        result.RequestPayloadJson = requestJson;
        var stopwatch  = Stopwatch.StartNew();

        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            try
            {
                var token  = await GetOrRefreshTokenAsync(credentials, ct);
                var client = BuildAuthenticatedClient(credentials.BaseUrl, token);

                using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(path, content, ct);

                var responseBody = await response.Content.ReadAsStringAsync(ct);
                result.ResponseRawJson = responseBody;
                result.HttpStatusCode  = (int)response.StatusCode;

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // Token expired mid-flight — invalidate and retry once
                    var key = $"{credentials.BaseUrl}|{credentials.Username}";
                    _tokenCache.TryRemove(key, out _);
                    if (attempt < MaxRetries) { await Task.Delay(RetryDelays[attempt - 1], ct); continue; }
                    result.Success = false;
                    result.ErrorMessage = "Ergani rejected the token (401). Credentials may have changed.";
                    break;
                }

                if ((int)response.StatusCode >= 500)
                {
                    result.IsServiceUnavailable = true;
                    result.ErrorMessage = $"Ergani service error HTTP {(int)response.StatusCode}. Attempt {attempt}/{MaxRetries}.";
                    if (attempt < MaxRetries) { await Task.Delay(RetryDelays[attempt - 1], ct); continue; }
                    result.Success = false;
                    break;
                }

                if (response.StatusCode == HttpStatusCode.BadRequest)
                {
                    // 400 = business error (wrong AFM etc.)
                    result.Success = false;
                    result.IsBusinessError = true;
                    try
                    {
                        using var doc = JsonDocument.Parse(responseBody);
                        result.BusinessErrorDescription =
                            doc.RootElement.TryGetProperty("message", out var msg)
                                ? msg.GetString() : responseBody;
                    }
                    catch { result.BusinessErrorDescription = responseBody; }
                    result.ErrorMessage = result.BusinessErrorDescription;
                    break;
                }

                if (!response.IsSuccessStatusCode)
                {
                    result.Success      = false;
                    result.ErrorMessage = $"Ergani returned HTTP {(int)response.StatusCode}.";
                    break;
                }

                try
                {
                    var data = JsonSerializer.Deserialize<TResponse>(responseBody, JsonOptions);
                    result.Data    = data;
                    result.Success = true;
                    _logger.LogInformation("Ergani {Path} success on attempt {A}/{M}.",
                        path, attempt, MaxRetries);
                    break;
                }
                catch (JsonException jex)
                {
                    result.Success      = false;
                    result.ErrorMessage = "Could not parse Ergani response.";
                    _logger.LogError(jex, "Ergani parse error at {Path}.", path);
                    break;
                }
            }
            catch (TaskCanceledException) when (ct.IsCancellationRequested)
            {
                result.Success = false; result.ErrorMessage = "Request cancelled."; break;
            }
            catch (TaskCanceledException)
            {
                result.IsServiceUnavailable = true;
                result.ErrorMessage = $"Timeout. Attempt {attempt}/{MaxRetries}.";
                if (attempt < MaxRetries) { await Task.Delay(RetryDelays[attempt - 1], ct); continue; }
                result.Success = false; break;
            }
            catch (HttpRequestException hEx)
            {
                result.IsServiceUnavailable = true;
                result.ErrorMessage = $"Network error: {hEx.Message}. Attempt {attempt}/{MaxRetries}.";
                if (attempt < MaxRetries) { await Task.Delay(RetryDelays[attempt - 1], ct); continue; }
                result.Success = false; break;
            }
        }

        stopwatch.Stop();
        result.DurationMs = stopwatch.ElapsedMilliseconds;
        return result;
    }

    // ── HTTP client factory helpers ───────────────────────────────────────

    private static readonly HashSet<string> AllowedApiHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "eservices.yeka.gr",
        "trialeservices.yeka.gr"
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
                "https://eservices.yeka.gr or https://trialeservices.yeka.gr.");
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
